using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.CredentialGuard;

/// <summary>
/// The key that signs the proofs, and the counter for their numbers, in their own private folder. The first start makes
/// them. The installer pins the public key, so a key that was lost and made again is trusted by nobody.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardProofKey : IDisposable
{
    internal const string KeyName = "proof-key", PublicName = "proof-key.pub", SequenceName = "proof-sequence";
    private const int MaximumBytes = 1024;
    private const long MaximumSequence = 9_007_199_254_740_991; // The proof format's limit.

    private readonly Lock gate = new();
    private readonly SafeFileHandle folder;
    private readonly ECDsa key = ECDsa.Create();
    private long last;

    /// <summary>DER SubjectPublicKeyInfo, as the verifier needs it.</summary>
    internal byte[] PublicKey { get; }

    internal GuardProofKey(string directory)
    {
        folder = PosixPrivateStorage.OpenDirectory(directory); // This and OpenReceipt also refuse extra macOS access rules.
        try
        {
            PosixPrivateStorage.Lock(folder);
            var saved = Read(KeyName);
            if (saved is null) Create();
            else
                try
                {
                    key.ImportPkcs8PrivateKey(saved, out var read);
                    if (read != saved.Length) throw new InvalidDataException("The proof key is damaged.");
                }
                finally { CryptographicOperations.ZeroMemory(saved); }
            PublicKey = key.ExportSubjectPublicKeyInfo();
            if (key.ExportParameters(false).Curve.Oid?.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
                Read(PublicName)?.AsSpan().SequenceEqual(PublicKey) != true ||
                !long.TryParse(Read(SequenceName), NumberStyles.None, CultureInfo.InvariantCulture, out last) || last > MaximumSequence)
                throw new InvalidDataException("The proof key or its counter is damaged.");
        }
        catch (Exception error)
        {
            Dispose();
            if (error is CryptographicException) throw new InvalidDataException("The proof key is damaged.", error);
            throw;
        }
    }

    /// <summary>The next number. It is on the disk before it is returned, so a restart never uses it again.</summary>
    internal long Next()
    {
        lock (gate)
        {
            if (last >= MaximumSequence) throw new InvalidDataException("The proof counter is used up.");
            Save(SequenceName, System.Text.Encoding.ASCII.GetBytes((last + 1).ToString(CultureInfo.InvariantCulture)));
            return ++last;
        }
    }

    internal byte[] Sign(SenderProof.Payload payload)
    {
        lock (gate) return SenderProof.Sign(payload, key);
    }

    // The private key is saved last. If the guard stops before that, the next start begins again.
    private void Create()
    {
        key.GenerateKey(ECCurve.NamedCurves.nistP256);
        Save(PublicName, key.ExportSubjectPublicKeyInfo());
        Save(SequenceName, "0"u8);
        var secret = key.ExportPkcs8PrivateKey();
        try { Save(KeyName, secret); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    private void Save(string name, ReadOnlySpan<byte> contents)
    {
        PosixPrivateStorage.PublishReceipt(folder, name, contents);
        PosixPrivateStorage.Sync(folder);
    }

    private byte[]? Read(string name)
    {
        using var handle = PosixPrivateStorage.OpenReceipt(folder, name);
        if (handle is null) return null;
        using var file = new FileStream(handle, FileAccess.Read);
        var bytes = new byte[MaximumBytes + 1];
        var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        try { return length <= MaximumBytes ? bytes[..length] : throw new InvalidDataException("A proof key file is too large."); }
        finally { CryptographicOperations.ZeroMemory(bytes); } // It may have held the private key.
    }

    public void Dispose()
    {
        key.Dispose();
        folder.Dispose();
    }
}
