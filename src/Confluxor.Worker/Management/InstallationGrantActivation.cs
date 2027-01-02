using System.Text.Json;
using System.Text.Json.Serialization;

namespace Confluxor.Worker.Management;

internal static partial class InstallationGrantActivation
{
    internal const string First = "uninitialized";
    internal sealed record Receipt(int Version, Guid Id, Guid Deployment, Guid? Previous, string PriorRevision,
        string Revision, string Operator, DateTimeOffset ActivatedAt,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? OwnerPrincipal = null);
    [JsonSerializable(typeof(Receipt))]
    private sealed partial class GrantReceiptJson : JsonSerializerContext;

    private static string Parent(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            string.IsNullOrEmpty(Path.GetFileName(path))) throw new InvalidDataException("Canonical absolute grant declaration required.");
        return Path.GetDirectoryName(path)!;
    }

    // Every supported activation opens the same stable gate. It never replaces or unlinks it.
    internal static IDisposable Hold(string path, bool writer)
    {
        var parent = Parent(path);
        var gate = path + ".lease";
        if (OperatingSystem.IsWindows())
        {
            using var directory = WindowsManagementStorage.HoldPrivateDirectory(parent);
            if (writer && !File.Exists(gate))
            {
                try { using var created = WindowsManagementStorage.CreatePrivateFile(gate); created.Flush(true); }
                catch (IOException) when (File.Exists(gate)) { }
            }
            return WindowsManagementStorage.OpenPrivateFile(gate, exclusive:writer);
        }
        using var dir = PosixPrivateStorage.OpenDirectory(parent);
        var basename = Path.GetFileName(gate);
        var handle = writer ? PosixPrivateStorage.OpenLockFile(parent, basename) :
            PosixPrivateStorage.OpenReceipt(dir, basename) ?? throw new IOException("Missing grant lease.");
        try
        {
            if (!PosixPrivateStorage.TryLock(handle, shared:!writer)) throw new IOException("A grant handoff or activation is active.");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static FileStream? OpenState(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // File.Exists would conflate access failure with a missing initial pin.
            try { _ = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            return WindowsManagementStorage.OpenPrivateFile(path);
        }
        using var parent = PosixPrivateStorage.OpenDirectory(Parent(path));
        return PosixPrivateStorage.OpenReceipt(parent, Path.GetFileName(path)) is {} file ? new FileStream(file, FileAccess.Read) : null;
    }

    private static byte[] ReadBounded(FileStream input)
    {
        if (input.Length is < 1 or > 4096) throw new InvalidDataException("Invalid grant activation record.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Invalid grant activation record length.");
        return bytes;
    }

    private static bool Digest(string text) => text.Length == 64 && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static Receipt? Active(string path, Guid deployment, Guid? owner = null)
    {
        using var pin = OpenState(path + ".active");
        if (pin == null) return null;
        var bytes = ReadBounded(pin);
        var receipt = JsonSerializer.Deserialize(bytes, GrantReceiptJson.Default.Receipt);
        if (receipt == null || receipt.Version != 1 || receipt.Id == Guid.Empty || receipt.Deployment != deployment || receipt.OwnerPrincipal != owner ||
            receipt.Revision == null || !Digest(receipt.Revision) || string.IsNullOrWhiteSpace(receipt.Operator))
            throw new InvalidDataException("Invalid installation grant activation.");
        using var evidence = OpenState(path + "." + receipt.Id.ToString("N") + ".receipt");
        if (evidence == null || !bytes.AsSpan().SequenceEqual(ReadBounded(evidence)))
            throw new InvalidDataException("Installation grant activation evidence is unavailable.");
        return receipt;
    }

    // Caller holds a lease across this read and the protected use of the result.
    internal static InstallationManagementApi.Current Read(string path, Guid deployment)
    {
        var receipt = Active(path, deployment);
        var declaration = InstallationManagementApi.ReadDeclaration(path, deployment);
        return receipt?.Revision == declaration.Revision ? declaration with { Activation = receipt.Id } :
            throw new InvalidDataException("The grant declaration has no matching activation.");
    }

    private static void Create(string path, byte[] bytes)
    {
        using var file = OperatingSystem.IsWindows() ? WindowsManagementStorage.CreatePrivateFile(path) :
            new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
                Share = FileShare.None, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
        file.Write(bytes);
        file.Flush(true);
    }

    internal static Guid Activate(string path, Guid deployment, string expected, string approved)
    {
        using var gate = Hold(path, writer:true);
        return ActivateLocked(path, deployment, null, expected, approved, () => InstallationManagementApi.ReadDeclaration(path, deployment).Revision);
    }

    // The caller owns the exclusive stable gate across every additional authority acknowledgement.
    internal static Guid ActivateLocked(string path, Guid deployment, Guid? owner, string expected, string approved, Func<string> readRevision)
    {
        if ((deployment == Guid.Empty) != (owner != null && owner != Guid.Empty) || expected != First && (!Guid.TryParseExact(expected, "D", out var expectedId) || expectedId == Guid.Empty || expectedId.ToString("D") != expected) || !Digest(approved))
            throw new InvalidDataException("An exact deployment, prior revision and approved digest are required.");
        var parent = Parent(path);
        using var directory = OperatingSystem.IsWindows() ? WindowsManagementStorage.HoldPrivateDirectory(parent) :
            (IDisposable)PosixPrivateStorage.OpenDirectory(parent);
        var declaration = readRevision();
        var prior = Active(path, deployment, owner);
        if (declaration != approved)
            throw new InvalidDataException("Staged declaration differs from approval.");
        var priorId = prior?.Id.ToString("D") ?? First;
        if (prior != null && approved == prior.Revision &&
            (expected == priorId || expected == (prior.Previous?.ToString("D") ?? First))) return prior.Id;
        if (priorId != expected)
            throw new InvalidDataException("Stale installation activation receipt.");
        using var windowsActor = OperatingSystem.IsWindows() ? System.Security.Principal.WindowsIdentity.GetCurrent() : null;
        var actor = OperatingSystem.IsWindows() ? windowsActor?.User?.Value :
            "uid/" + PosixPrivateStorage.User.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (actor == null) throw new InvalidDataException("Missing local operator identity.");
        var receipt = new Receipt(1, Guid.NewGuid(), deployment, prior?.Id, prior?.Revision ?? First, approved, actor, DateTimeOffset.UtcNow, owner);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(receipt, GrantReceiptJson.Default.Receipt);
        var record = path + "." + receipt.Id.ToString("N") + ".receipt";
        var temporary = record + ".pending";
        Create(record, bytes);
        if (!OperatingSystem.IsWindows()) PosixPrivateStorage.Sync((Microsoft.Win32.SafeHandles.SafeFileHandle)directory);
        Create(temporary, bytes);
        try
        {
            if (OperatingSystem.IsWindows()) WindowsManagementStorage.PublishPrivateInventory(temporary, path + ".active");
            else
            {
                File.Move(temporary, path + ".active", overwrite:true);
                PosixPrivateStorage.Sync((Microsoft.Win32.SafeHandles.SafeFileHandle)directory);
            }
        }
        finally { File.Delete(temporary); }
        return receipt.Id;
    }

    /// <summary>
    /// Writes the active declaration again with the two ChatGPT sign-in grants for the owner of a personal installation,
    /// so that nobody edits the file by hand. It activates nothing: the owner approves the returned digest with
    /// <c>activate</c>. A declaration that has changes nobody activated is left as it is.
    /// </summary>
    internal static (Guid Activation, string Revision) PrepareProviderSignIn(string path, Guid owner)
    {
        using var gate = Hold(path, writer:true);
        var current = Read(path, owner);
        if (WithProviderSignIn(current.Grants, owner) is not { } next) return (current.Activation, current.Revision);
        Replace(path, next.Bytes);
        return (current.Activation, next.Revision);
    }

    /// <summary>
    /// Gives the owner of a personal installation the two ChatGPT sign-in grants in one step, for a caller that has asked
    /// the owner natively. It creates the declaration when there is none, adds nothing but the two grants and can be
    /// repeated after an interruption. A declaration that has other changes nobody activated is left as it is.
    /// </summary>
    internal static Guid EnableProviderSignIn(string path, Guid owner)
    {
        using var gate = Hold(path, writer:true);
        string Revision() => InstallationManagementApi.ReadDeclaration(path, owner).Revision;
        if (Active(path, owner) is not { } active)
        {
            var first = WithProviderSignIn(new HashSet<InstallationManagementApi.Entry>(), owner)!.Value;
            // An interrupted first step leaves exactly this file. Anything else was written by someone and needs its own approval.
            if (!Path.Exists(path)) Replace(path, first.Bytes);
            return ActivateLocked(path, owner, null, First, first.Revision, Revision);
        }
        // The file that the activation approved is kept until the next one is active. Its digest proves what was there.
        var approved = path + "." + active.Id.ToString("N") + ".approved";
        var declaration = InstallationManagementApi.ReadDeclaration(path, owner);
        if (declaration.Revision == active.Revision)
        {
            File.Delete(approved);
            if (WithProviderSignIn(declaration.Grants, owner) is not { } next) return active.Id;
            Create(approved, File.ReadAllBytes(path));
            Replace(path, next.Bytes);
        }
        if (!Path.Exists(approved) || InstallationManagementApi.ReadDeclaration(approved, owner) is var before &&
            before.Revision != active.Revision) throw new InvalidDataException("The grant declaration has changes that nobody activated.");
        if (WithProviderSignIn(before.Grants, owner) is not { } expected)
            throw new InvalidDataException("The grant declaration has changes that nobody activated.");
        var id = ActivateLocked(path, owner, null, active.Id.ToString("D"), expected.Revision, Revision);
        File.Delete(approved);
        return id;
    }

    // Null when the owner already has both grants.
    private static (byte[] Bytes, string Revision)? WithProviderSignIn(IReadOnlySet<InstallationManagementApi.Entry> grants, Guid owner)
    {
        var missing = new[] { InstallationManagementApi.ProviderSignInRead, InstallationManagementApi.ProviderSignInManage }
            .Where(operation => !grants.Contains(new(owner, operation)))
            .Select(operation => new InstallationManagementApi.Entry(owner, operation)).ToArray();
        if (missing.Length == 0) return null;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new InstallationManagementApi.Manifest(1, owner, [.. grants
                .Concat(missing).OrderBy(entry => entry.Principal).ThenBy(entry => entry.Operation, StringComparer.Ordinal)
                .ThenBy(entry => entry.Workspace)]),
            InstallationManagementApi.Wire.Default.Manifest);
        if (bytes.Length > 128 * 1024) throw new InvalidDataException("Invalid installation grant file size.");
        return (bytes, InstallationManagementApi.Parse(bytes, owner).Revision);
    }

    private static void Replace(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        Create(temporary, bytes);
        try
        {
            if (OperatingSystem.IsWindows()) WindowsManagementStorage.PublishPrivateInventory(temporary, path);
            else
            {
                using var directory = PosixPrivateStorage.OpenDirectory(Parent(path));
                File.Move(temporary, path, overwrite:true);
                PosixPrivateStorage.Sync(directory);
            }
        }
        finally { File.Delete(temporary); }
    }

    internal static int Run(string[] args)
    {
        try
        {
            if (args is ["status", var file, var owner] && Guid.TryParseExact(owner, "D", out var installation) && installation != Guid.Empty)
            {
                using var gate = Hold(file, writer:false);
                var current = Active(file, installation) ?? throw new InvalidDataException("Missing activation.");
                Console.WriteLine(current.Id.ToString("D"));
                return 0;
            }
            if (args is ["prepare-provider-sign-in", var declaration, var principal] &&
                Guid.TryParseExact(principal, "D", out var account) && account != Guid.Empty)
            {
                var (active, revision) = PrepareProviderSignIn(declaration, account);
                Console.WriteLine($"{active:D} {revision}");
                return 0;
            }
            if (args is ["enable-provider-sign-in", var target, var holder] &&
                Guid.TryParseExact(holder, "D", out var principalId) && principalId != Guid.Empty)
            {
                Console.WriteLine(EnableProviderSignIn(target, principalId).ToString("D"));
                return 0;
            }
            if (args is not ["activate", var path, var id, var expected, var approved] || !Guid.TryParseExact(id, "D", out var deployment))
                throw new InvalidDataException();
            Console.WriteLine(Activate(path, deployment, expected, approved).ToString("D"));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine("Installation grant activation refused. Check the private declaration, active revision and outstanding disclosures.");
            return 2;
        }
    }
}
