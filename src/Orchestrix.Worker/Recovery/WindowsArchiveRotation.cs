using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Recovery;

/// <summary>Custody-approved single-archive rotation with private NTFS progress and separately verified replacement custody.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsArchiveRotation
{
    internal static async Task RunAsync(string[] arguments, CancellationToken token)
    {
        if (arguments is not [var action, "--scratch", var scratch, "--plan", var planPath,
            "--source", var source, "--replacement-certificate", var certificate, "--recovery-key", var recoveryKey,
            "--approved-plan-sha256", var planPin, "--openssl", var openssl, "--openssl-sha256", var toolPin,
            .. var confirmation] || action is not ("rotate-stage" or "rotate-confirm") ||
            !WindowsArchive.ValidDigest(planPin) || !WindowsArchive.ValidDigest(toolPin))
            throw new ArgumentException("Invalid Windows CMS rotation arguments.");

        var confirm = action == "rotate-confirm";
        string? replacementPin = null;
        if (confirm && confirmation is ["--approved-replacement-sha256", var pin] && WindowsArchive.ValidDigest(pin))
            replacementPin = pin.ToLowerInvariant();
        else if (confirm || confirmation.Length != 0)
            throw new ArgumentException("Confirmation requires the independently approved replacement digest.");

        using var directory = WindowsManagementStorage.HoldPrivateDirectory(scratch);
        var lockPath = Path.Combine(scratch, "rotation.lock");
        if (!Exists(lockPath))
            WindowsManagementStorage.CreatePrivateFile(lockPath).Dispose();
        using var rotationLock = WindowsManagementStorage.OpenPrivateFile(lockPath, exclusive: true);

        planPin = planPin.ToLowerInvariant();
        var planBytes = ReadSmallFile(planPath);
        RequireDigest(Convert.ToHexStringLower(SHA256.HashData(planBytes)), planPin);
        var plan = ReadPlan(planBytes);

        var intent = Path.Combine(scratch, "intent.json");
        var staged = Path.Combine(scratch, "staged.json");
        var verified = Path.Combine(scratch, "verified.json");
        var candidate = Path.Combine(scratch, "replacement.cms");
        var plain = Path.Combine(scratch, "source.private");
        var check = Path.Combine(scratch, "replacement.private");

        // Hold caller-supplied leaves throughout the operation. OpenSSL and the
        // transform reopen these paths under the same pinned ancestry and sharing restrictions.
        using var sourceAuthority = WindowsManagementStorage.HoldPrivateDirectory(Path.GetDirectoryName(source)!);
        using var certificateAuthority = WindowsManagementStorage.HoldPrivateDirectory(Path.GetDirectoryName(certificate)!);
        using var keyAuthority = WindowsManagementStorage.HoldPrivateDirectory(Path.GetDirectoryName(recoveryKey)!);
        using var sourceLeaf = WindowsManagementStorage.OpenPrivateFile(source);
        using var certificateLeaf = WindowsManagementStorage.OpenPrivateFile(certificate);
        using var keyLeaf = WindowsManagementStorage.OpenPrivateFile(recoveryKey);
        RequireDigest(Convert.ToHexStringLower(await SHA256.HashDataAsync(sourceLeaf, token)), plan.Source);
        var replacementKey = await WindowsArchive.KeyPinAsync(certificate, true, plan.Certificate, openssl, toolPin, token);
        if (replacementKey == plan.PreviousKey)
            throw new InvalidDataException("Rotation requires a different recipient key.");
        RequireDigest(await WindowsArchive.KeyPinAsync(recoveryKey, false, null, openssl, toolPin, token),
            confirm ? replacementKey : plan.PreviousKey);

        byte[] binding = Receipt(planPin, null, null);
        if (!MatchReceipt(intent, binding))
        {
            if (confirm || new[] { candidate, staged, verified, plain, check }.Any(Exists))
                throw new InvalidDataException("Migration progress has no approved intent.");
            Publish(intent, binding);
        }

        var ciphertext = Exists(candidate) ? await DigestAsync(candidate, token) : null;
        var statement = Receipt(planPin, ciphertext, replacementKey);
        var hasStage = MatchReceipt(staged, statement);
        var hasVerification = MatchReceipt(verified, statement);
        if (((hasStage || hasVerification) && ciphertext is null) || (hasVerification && !hasStage))
            throw new InvalidDataException("Migration progress is incomplete.");

        if (confirm)
        {
            RequireDigest(ciphertext, replacementPin!);
            await RemoveVerifiedPlaintextAsync(check, plan.Plaintext, token);
            await WindowsArchive.TransformAsync("recover", candidate, check, recoveryKey, replacementPin!, openssl, toolPin, token);
            RequireDigest(await DigestAsync(check, token), plan.Plaintext);
            if (!hasStage) Publish(staged, statement);
            if (!hasVerification) Publish(verified, statement);
            await RemoveVerifiedPlaintextAsync(check, plan.Plaintext, token);
        }
        else if (!hasStage)
        {
            if (ciphertext is not null)
                throw new InvalidDataException("Replacement custody must confirm the unstaged ciphertext.");
            if (!Exists(plain))
                await WindowsArchive.TransformAsync("recover", source, plain, recoveryKey, plan.Source, openssl, toolPin, token);
            RequireDigest(await DigestAsync(plain, token), plan.Plaintext);
            ciphertext = await WindowsArchive.TransformAsync("protect", plain, candidate, certificate, plan.Certificate,
                openssl, toolPin, token);
            Publish(staged, Receipt(planPin, ciphertext, replacementKey));
        }
        await RemoveVerifiedPlaintextAsync(plain, plan.Plaintext, token);
        Console.WriteLine(confirm || hasVerification ? $"verified {ciphertext}" : $"staged {ciphertext}");
    }

    private static (string Source, string Plaintext, string PreviousKey, string Certificate) ReadPlan(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
        var fields = document.RootElement;
        if (fields.ValueKind != JsonValueKind.Object || fields.EnumerateObject().Count() != 7 ||
            !fields.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != 1 ||
            Text("profile") != WindowsArchive.Profile ||
            Text("purpose") is not ("database" or "runtime-state" or "governance-evidence"))
            throw new InvalidDataException("Unsupported rotation plan.");
        return (Pin("sourceCiphertextSha256"), Pin("sourcePlaintextSha256"),
            Pin("previousKeySpkiSha256"), Pin("replacementCertificateSha256"));

        string? Text(string key) => fields.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        string Pin(string key) => Text(key) is { } value && WindowsArchive.ValidDigest(value) && value == value.ToLowerInvariant()
            ? value : throw new InvalidDataException("Invalid rotation identity.");
    }

    private static byte[] Receipt(string plan, string? ciphertext, string? recipient) => ciphertext is null
        ? System.Text.Encoding.UTF8.GetBytes($"{{\"planSha256\":\"{plan}\",\"version\":1}}\n")
        : System.Text.Encoding.UTF8.GetBytes(
            $"{{\"planSha256\":\"{plan}\",\"replacementCiphertextSha256\":\"{ciphertext}\",\"replacementKeySpkiSha256\":\"{recipient}\",\"version\":1}}\n");

    private static byte[] ReadSmallFile(string path)
    {
        using var input = WindowsManagementStorage.OpenPrivateFile(path);
        if (input.Length is <= 0 or > 8192)
            throw new InvalidDataException("Invalid rotation metadata size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    private static bool MatchReceipt(string path, byte[] expected)
    {
        if (!Exists(path)) return false;
        if (!ReadSmallFile(path).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("Rotation progress differs from the approved operation.");
        return true;
    }

    private static void Publish(string path, byte[] bytes)
    {
        var pending = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".receipt-stage");
        var created = false;
        try
        {
            using (var output = WindowsManagementStorage.CreatePrivateFile(pending))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            WindowsManagementStorage.PublishPrivateFile(pending, path);
            created = false;
        }
        finally
        {
            if (created) File.Delete(pending);
        }
    }

    private static async Task<string> DigestAsync(string path, CancellationToken token)
    {
        using var input = WindowsManagementStorage.OpenPrivateFile(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token));
    }

    private static async Task RemoveVerifiedPlaintextAsync(string path, string expected, CancellationToken token)
    {
        if (!Exists(path)) return;
        RequireDigest(await DigestAsync(path, token), expected);
        File.Delete(path);
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }

    private static void RequireDigest(string? actual, string expected)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new InvalidDataException("Rotation digest check failed.");
    }
}
