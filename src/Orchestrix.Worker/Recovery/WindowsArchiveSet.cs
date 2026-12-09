using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Recovery;

/// <summary>Single writer and recovery authority for an operator-controlled NTFS CMS archive set.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsArchiveSet(string root, string openssl, string toolPin)
{
    private const int MaximumDocument = 2 * 1024 * 1024;
    private const string InventoryName = "archive-set-inventory-v1.json";
    private readonly string inventory = Path.Combine(root, InventoryName);

    internal static async Task RunAsync(string[] args, CancellationToken token)
    {
        if (args is not [var action, "--root", var root, "--approval", var plan,
            "--approved-sha256", var pin, "--openssl", var openssl, "--openssl-sha256", var toolPin, .. var rest] ||
            !Digest(pin) || !Digest(toolPin))
            throw new ArgumentException("Invalid archive-set arguments.");
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < rest.Length; i += 2)
            if (i + 1 == rest.Length || !options.TryAdd(rest[i], rest[i + 1]))
                throw new ArgumentException("Invalid archive-set option.");
        var expectedOptions = action switch
        {
            "set-init" or "set-begin" => new[] { "--certificate" },
            "set-write" => ["--certificate", "--source"],
            "set-confirm" => ["--key"],
            "set-stage" => ["--key", "--certificate"],
            "set-recover" => ["--key", "--destination"],
            "set-confirm-write" => ["--key"],
            "set-activate" or "set-withdraw" or "set-retire" or "set-status" => [],
            _ => throw new ArgumentException("Unknown archive-set action.")
        };
        if (!options.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(expectedOptions))
            throw new ArgumentException("Archive-set options differ from the action.");

        using var directory = WindowsManagementStorage.HoldPrivateDirectory(root);
        var lockPath = Path.Combine(root, "archive-set-v1.lock");
        if (!Exists(lockPath))
        {
            try { WindowsManagementStorage.CreatePrivateFile(lockPath).Dispose(); }
            catch (IOException) when (Exists(lockPath)) { }
        }
        using var gate = WindowsManagementStorage.OpenPrivateFile(lockPath, exclusive: true);
        using var planAuthority = WindowsManagementStorage.HoldPrivateDirectory(Path.GetDirectoryName(plan)!);
        var approvalBytes = Read(plan);
        Require(Hash(approvalBytes) == pin, "Independent approval digest differs.");
        var approval = JsonSerializer.Deserialize(approvalBytes, WindowsArchiveSetJson.Default.WindowsArchiveSetApproval)
            ?? throw new InvalidDataException("Missing archive-set approval.");
        Require(approval.Version == 1 && approval.Set != Guid.Empty && approval.Action == action, "Invalid archive-set approval.");
        var owner = new WindowsArchiveSet(root, openssl, toolPin);
        var state = Exists(owner.inventory) ? JsonSerializer.Deserialize(Read(owner.inventory), WindowsArchiveSetJson.Default.WindowsArchiveSetInventory)
            ?? throw new InvalidDataException("Invalid archive-set inventory.") : null;
        if (state is null)
        {
            Require(action == "set-init" && approval.Writer is { Epoch: 1 } && Valid(approval.Writer),
                "An independently approved initial writer is required.");
            var writer = approval.Writer!;
            await owner.CertificateAsync(options["--certificate"], writer, token);
            owner.Save(new(1, approval.Set, writer, [], new() { [1] = new(writer, "active") }, null, null,
                new() { [action] = pin }));
            Console.WriteLine("initialized");
            return;
        }

        Require(state.Version == 1 && state.Set == approval.Set && Valid(state.Writer) &&
            state.Readers.GetValueOrDefault(state.Writer.Epoch) == new WindowsArchiveSetReader(state.Writer, "active"),
            "Inventory differs from archive-set authority.");
        var outcome = await owner.ApplyAsync(state, approval, pin, options, token);
        Console.WriteLine(outcome);
    }

    private async Task<string> ApplyAsync(WindowsArchiveSetInventory state, WindowsArchiveSetApproval approval,
        string pin, IReadOnlyDictionary<string, string> options, CancellationToken token)
    {
        var action = approval.Action;
        if (action == "set-status")
            return JsonSerializer.Serialize(state, WindowsArchiveSetJson.Default.WindowsArchiveSetInventory);
        if (state.Actions.GetValueOrDefault(action) == pin)
            return "applied";
        return action switch
        {
            "set-write" or "set-confirm-write" => await WriteAsync(state, approval, pin, options, token),
            "set-begin" => await BeginAsync(),
            "set-stage" or "set-confirm" => await CopyAsync(state, approval, pin, options, token),
            "set-activate" => await ActivateAsync(),
            "set-withdraw" or "set-retire" => ChangeReader(),
            "set-recover" => await RecoverAsync(),
            _ => throw new InvalidDataException("The archive set already exists.")
        };

        async Task<string> BeginAsync()
        {
            var next = approval.Writer;
            if (state.Rotation is { } active)
            {
                Require(active.Approval == pin, "A different archive-set rotation is active.");
                return "fenced";
            }
            Require(state.Pending is null && approval.Epoch == state.Writer.Epoch &&
                next is not null && Valid(next) && (long)next.Epoch == (long)state.Writer.Epoch + 1 &&
                next.Reader != state.Writer.Reader, "Rotation does not follow the active writer.");
            await CertificateAsync(options["--certificate"], next!, token);
            Save(state with { Rotation = new(pin, next!, [], []) });
            return "fenced";
        }

        async Task<string> ActivateAsync()
        {
            var rotation = CurrentRotation(state, approval);
            Require(rotation.Confirmed.Count == state.Archives.Count &&
                rotation.Confirmed.Keys.ToHashSet().SetEquals(state.Archives.Keys) &&
                ConfirmationSeal(rotation) == approval.Inventory, "Replacement inventory lacks independently confirmed copies.");
            foreach (var (id, copy) in rotation.Confirmed)
            {
                await RequireFileAsync(Copy(id, rotation.Writer.Epoch), copy.Ciphertext, token);
                state.Archives[id].Copies.Add(rotation.Writer.Epoch, copy.Ciphertext);
            }
            state.Readers.Add(rotation.Writer.Epoch, new(rotation.Writer, "active"));
            state.Actions["set-begin"] = rotation.Approval;
            state.Actions[action] = pin;
            Save(state with { Writer = rotation.Writer, Rotation = null });
            return "activated";
        }

        string ChangeReader()
        {
            var reader = state.Readers.GetValueOrDefault(approval.Epoch);
            Require(state.Rotation is null && approval.Epoch != state.Writer.Epoch && reader is not null &&
                reader.Recipient.Reader == approval.Reader, "Reader authority differs from the approval.");
            var withdraw = action == "set-withdraw";
            Require(reader!.State == (withdraw ? "active" : "historical"), "Reader transition is stale.");
            if (!withdraw)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Require(!state.Archives.Values.Any(entry => entry.RetainUntil >= now && entry.Copies.ContainsKey(approval.Epoch)),
                    "Retention still requires this historical reader.");
            }
            state.Readers[approval.Epoch] = reader with { State = withdraw ? "historical" : "retired" };
            state.Actions[action] = pin;
            Save(state);
            return withdraw ? "withdrawn" : "retired";
        }

        async Task<string> RecoverAsync()
        {
            var entry = Archive(state, approval.Archive);
            var reader = state.Readers.GetValueOrDefault(approval.Epoch);
            Require(approval.Historical.HasValue && reader?.State == (approval.Historical.Value ? "historical" : "active") &&
                entry.Copies.GetValueOrDefault(approval.Epoch) == approval.Ciphertext && Digest(approval.Ciphertext) &&
                approval.Destination == options["--destination"],
                "Recovery approval differs from the current reader or archive.");
            var key = options["--key"];
            using var custody = HoldMaterial(key);
            await ReaderAsync(key, reader!.Recipient, token);
            await TransformAsync("recover", Copy(approval.Archive, approval.Epoch), options["--destination"],
                key, approval.Ciphertext!, token);
            return "recovered";
        }
    }

    private async Task<string> WriteAsync(WindowsArchiveSetInventory state, WindowsArchiveSetApproval approval,
        string pin, IReadOnlyDictionary<string, string> options, CancellationToken token)
    {
        var confirm = approval.Action == "set-confirm-write";
        var id = approval.Archive;
        if (id != Guid.Empty && state.Archives.TryGetValue(id, out var prior))
        {
            Require(confirm ? prior.Confirmation == pin : prior.Approval == pin, "Archive identity already has different authority.");
            var original = prior.Copies[approval.Epoch];
            await RequireFileAsync(Copy(id, approval.Epoch), original, token);
            return "written " + original;
        }

        Require(id != Guid.Empty && state.Rotation is null && approval.Epoch == state.Writer.Epoch &&
            state.Archives.Count < 4096, "Writer is fenced or inventory is full.");
        var output = Copy(id, state.Writer.Epoch);
        WindowsArchiveSetPending pending;
        string ciphertext;
        if (confirm)
        {
            pending = state.Pending ?? throw new InvalidDataException("There is no pending archive write.");
            Require(pending.Archive == id && pending.Approval == approval.Rotation && Digest(approval.Ciphertext),
                "Confirmation differs from the acknowledged write.");
            ciphertext = approval.Ciphertext!;
            await VerifyCopyAsync(id, output, state.Writer, options["--key"], ciphertext, pending.Plaintext, token);
        }
        else
        {
            Require(Digest(approval.Plaintext) && approval.RetainUntil > DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                "The write approval has invalid plaintext or retention.");
            pending = new(pin, id, approval.Plaintext!, approval.RetainUntil);
            Require((state.Pending is null || state.Pending == pending) && !Exists(output),
                "An interrupted publication requires independent confirmation.");
            var certificate = options["--certificate"];
            var source = options["--source"];
            using var custody = HoldMaterial(certificate);
            using var input = HoldMaterial(source);
            await CertificateAsync(certificate, state.Writer, token);
            await RequireFileAsync(source, pending.Plaintext, token);
            if (state.Pending is null) Save(state with { Pending = pending });
            ciphertext = await TransformAsync("protect", source, output, certificate, state.Writer.Certificate, token);
        }
        state.Archives.Add(id, new(pending.Plaintext, pending.RetainUntil, pending.Approval, confirm ? pin : null,
            new() { [state.Writer.Epoch] = ciphertext }));
        Save(state with { Pending = null });
        return "written " + ciphertext;
    }

    private async Task<string> CopyAsync(WindowsArchiveSetInventory state, WindowsArchiveSetApproval approval,
        string pin, IReadOnlyDictionary<string, string> options, CancellationToken token)
    {
        var rotation = CurrentRotation(state, approval);
        var id = approval.Archive;
        var archive = Archive(state, id);
        var source = Copy(id, state.Writer.Epoch);
        var output = Copy(id, rotation.Writer.Epoch);
        var oldSeal = archive.Copies[state.Writer.Epoch];
        await RequireFileAsync(source, oldSeal, token);
        var key = options["--key"];
        var scratch = Path.Combine(root, $"stage-{id:N}-{rotation.Writer.Epoch:D10}.private");
        using var custody = HoldMaterial(key);
        if (approval.Action == "set-confirm")
        {
            var exact = approval.Ciphertext;
            Require(Digest(exact) && (!rotation.Staged.TryGetValue(id, out var staged) || staged == exact) &&
                (!rotation.Confirmed.TryGetValue(id, out var confirmed) || confirmed.Approval == pin),
                "Confirmation differs from retained rotation evidence.");
            await VerifyCopyAsync(id, output, rotation.Writer, key, exact!, archive.Plaintext, token);
            await RemoveScratchAsync(scratch, archive.Plaintext, token);
            rotation.Staged[id] = exact!;
            rotation.Confirmed[id] = new(exact!, pin);
            Save(state);
            return "verified " + exact + " inventory " + ConfirmationSeal(rotation);
        }
        if (rotation.Staged.TryGetValue(id, out var prior))
        {
            await RequireFileAsync(output, prior, token);
            await RemoveScratchAsync(scratch, archive.Plaintext, token);
            return "staged " + prior;
        }

        Require(!Exists(output), "An interrupted replacement requires independent confirmation.");
        var certificate = options["--certificate"];
        using var certificateCustody = HoldMaterial(certificate);
        await ReaderAsync(key, state.Writer, token);
        await CertificateAsync(certificate, rotation.Writer, token);
        if (!Exists(scratch)) await TransformAsync("recover", source, scratch, key, oldSeal, token);
        await RequireFileAsync(scratch, archive.Plaintext, token);
        var seal = await TransformAsync("protect", scratch, output, certificate, rotation.Writer.Certificate, token);
        await RemoveScratchAsync(scratch, archive.Plaintext, token);
        rotation.Staged.Add(id, seal);
        Save(state);
        return "staged " + seal;
    }

    private async Task VerifyCopyAsync(Guid id, string source, WindowsArchiveSetRecipient reader, string key, string ciphertext,
        string plaintext, CancellationToken token)
    {
        using var custody = HoldMaterial(key);
        await ReaderAsync(key, reader, token);
        await RequireFileAsync(source, ciphertext, token);
        var scratch = Path.Combine(root, $"verify-{id:N}-{reader.Epoch:D10}.private");
        // A previous plaintext never proves that the current ciphertext decrypts under this key.
        await RemoveScratchAsync(scratch, plaintext, token);
        try
        {
            Require(await TransformAsync("recover", source, scratch, key, ciphertext, token) == plaintext,
                "Recovered bytes differ from the original sealed plaintext.");
        }
        finally
        {
            if (Exists(scratch)) File.Delete(scratch);
        }
    }

    private void Save(WindowsArchiveSetInventory state)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, WindowsArchiveSetJson.Default.WindowsArchiveSetInventory);
        Require(bytes.Length <= MaximumDocument, "Archive inventory exceeds the bound.");
        var pending = Path.Combine(root, Guid.NewGuid().ToString("N") + ".inventory-stage");
        var created = false;
        try
        {
            using (var output = WindowsManagementStorage.CreatePrivateFile(pending))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            WindowsManagementStorage.PublishPrivateInventory(pending, inventory);
            created = false;
        }
        finally
        {
            if (created) File.Delete(pending);
        }
    }

    private async Task CertificateAsync(string path, WindowsArchiveSetRecipient recipient, CancellationToken token)
    {
        using var custody = HoldMaterial(path);
        Require(await WindowsArchive.KeyPinAsync(path, true, recipient.Certificate, openssl, toolPin, token) == recipient.Reader,
            "Replacement certificate differs from its independently bound reader.");
    }

    private async Task ReaderAsync(string path, WindowsArchiveSetRecipient recipient, CancellationToken token) =>
        Require(await WindowsArchive.KeyPinAsync(path, false, null, openssl, toolPin, token) == recipient.Reader,
            "Recovery key differs from the approved reader.");

    private Task<string> TransformAsync(string action, string input, string output, string key, string pin, CancellationToken token) =>
        WindowsArchive.TransformAsync(action, input, output, key, pin, openssl, toolPin, token);

    private string Copy(Guid archive, int generation) =>
        Path.Combine(root, FormattableString.Invariant($"{archive:N}.{generation}.cms"));

    private static string ConfirmationSeal(WindowsArchiveSetRotation rotation)
    {
        var rows = rotation.Confirmed.OrderBy(pair => pair.Key).Select(pair =>
            $"{pair.Key:N} {pair.Value.Ciphertext} {pair.Value.Approval}\n");
        return Hash(Encoding.UTF8.GetBytes("orchestrix-ntfs-archive-confirmations-v1\n" + string.Concat(rows)));
    }

    private static async Task RemoveScratchAsync(string path, string expected, CancellationToken token)
    {
        if (!Exists(path)) return;
        await RequireFileAsync(path, expected, token);
        File.Delete(path);
    }

    private static async Task RequireFileAsync(string path, string expected, CancellationToken token)
    {
        using var file = WindowsManagementStorage.OpenPrivateFile(path);
        Require(Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token)) == expected, "Archive material differs from its seal.");
    }

    private static byte[] Read(string path)
    {
        using var file = WindowsManagementStorage.OpenPrivateFile(path);
        Require(file.Length is > 0 and <= MaximumDocument, "Invalid archive-set document size.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static IDisposable HoldMaterial(string path)
    {
        var ancestry = WindowsManagementStorage.HoldPrivateDirectory(Path.GetDirectoryName(path)!);
        try { return new Material(ancestry, WindowsManagementStorage.OpenPrivateFile(path)); }
        catch { ancestry.Dispose(); throw; }
    }

    private sealed class Material(IDisposable ancestry, FileStream leaf) : IDisposable
    {
        public void Dispose()
        {
            try { leaf.Dispose(); }
            finally { ancestry.Dispose(); }
        }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }

    private static WindowsArchiveSetRotation CurrentRotation(WindowsArchiveSetInventory state, WindowsArchiveSetApproval approval) =>
        state.Rotation is { } rotation && rotation.Approval == approval.Rotation ? rotation :
            throw new InvalidDataException("The approved archive rotation is no longer current.");
    private static WindowsArchiveSetEntry Archive(WindowsArchiveSetInventory state, Guid id) =>
        state.Archives.GetValueOrDefault(id) ?? throw new InvalidDataException("Archive identity is absent.");
    private static bool Valid(WindowsArchiveSetRecipient value) =>
        value.Epoch > 0 && Digest(value.Certificate) && Digest(value.Reader);
    private static bool Digest(string? value) => value is { Length: 64 } &&
        value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}

internal sealed record WindowsArchiveSetApproval(int Version, Guid Set, string Action, int Epoch, Guid Archive,
    WindowsArchiveSetRecipient? Writer, string? Reader, string? Plaintext, long RetainUntil, string? Rotation,
    string? Ciphertext, string? Inventory, bool? Historical, string? Destination);
internal sealed record WindowsArchiveSetRecipient(int Epoch, string Certificate, string Reader);
internal sealed record WindowsArchiveSetReader(WindowsArchiveSetRecipient Recipient, string State);
internal sealed record WindowsArchiveSetPending(string Approval, Guid Archive, string Plaintext, long RetainUntil);
internal sealed record WindowsArchiveSetEntry(string Plaintext, long RetainUntil, string Approval, string? Confirmation,
    Dictionary<int, string> Copies);
internal sealed record WindowsArchiveSetCopy(string Ciphertext, string Approval);
internal sealed record WindowsArchiveSetRotation(string Approval, WindowsArchiveSetRecipient Writer,
    Dictionary<Guid, string> Staged, Dictionary<Guid, WindowsArchiveSetCopy> Confirmed);
internal sealed record WindowsArchiveSetInventory(int Version, Guid Set, WindowsArchiveSetRecipient Writer,
    Dictionary<Guid, WindowsArchiveSetEntry> Archives, Dictionary<int, WindowsArchiveSetReader> Readers,
    WindowsArchiveSetRotation? Rotation, WindowsArchiveSetPending? Pending, Dictionary<string, string> Actions);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false, RespectNullableAnnotations = true, MaxDepth = 8)]
[JsonSerializable(typeof(WindowsArchiveSetApproval))]
[JsonSerializable(typeof(WindowsArchiveSetInventory))]
internal sealed partial class WindowsArchiveSetJson : JsonSerializerContext;
