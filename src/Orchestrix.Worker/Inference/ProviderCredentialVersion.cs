using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Inference;

internal static class ProviderCredentialVersion
{
    private const int KeyBytes = 32;
    private const int CredentialLimit = 8192;
    private static string Name(Guid version) => version != Guid.Empty ? version.ToString("N")+".cred" :
        throw new InvalidDataException("Missing provider credential version.");

    internal static void RequireNotRetired(SafeFileHandle directory, Guid version)
    {
        using var retirement = PosixPrivateStorage.OpenReceipt(directory, version.ToString("N") + ".retired");
        if (retirement is not null)
            throw new InvalidDataException("Provider credential version has been retired.");
    }

    internal static string Stage(string directory, Guid version, Stream input)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        RequireNotRetired(parent, version);
        var target = Path.Combine(directory,Name(version));
        var data = new byte[CredentialLimit+1];
        var key = RandomNumberGenerator.GetBytes(KeyBytes);
        var temp = Path.Combine(directory,".stage-"+Guid.NewGuid().ToString("N"));
        try
        {
            var length = input.ReadAtLeast(data,data.Length,throwOnEndOfStream:false);
            if (length is < 1 or > CredentialLimit) throw new InvalidDataException("Credential envelope size.");
            var credential = JsonSerializer.Deserialize<GatewayInferenceProvider.Credential>(data.AsSpan(0,length),QualifiedGateway.Json);
            if (credential == null || string.IsNullOrWhiteSpace(credential.Token)) throw new InvalidDataException("Invalid provider envelope.");
            using (var output = new FileStream(temp,new FileStreamOptions { Mode=FileMode.CreateNew, Access=FileAccess.Write,
                Share=FileShare.None, UnixCreateMode=UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            {
                output.Write(key);
                output.Write(data.AsSpan(0,length));
                output.Flush(true);
            }
            File.Move(temp,target,overwrite:false);
            PosixPrivateStorage.Sync(parent);
            return Convert.ToHexStringLower(HMACSHA256.HashData(key,data.AsSpan(0,length)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
            CryptographicOperations.ZeroMemory(key);
            File.Delete(temp);
        }
    }

    private static byte[] Load(string directory, Guid version)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var parent = PosixPrivateStorage.OpenDirectory(directory);
        RequireNotRetired(parent, version);
        var descriptor = PosixPrivateStorage.OpenReceipt(parent,Name(version)) ?? throw new IOException("Missing provider credential version.");
        using var stream = new FileStream(descriptor,FileAccess.Read);
        if (stream.Length <= KeyBytes || stream.Length > KeyBytes+CredentialLimit) throw new InvalidDataException("Invalid provider version length.");
        var bytes = new byte[(int)stream.Length];
        try
        {
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Provider version changed during read.");
            return bytes;
        }
        catch { CryptographicOperations.ZeroMemory(bytes); throw; }
    }

    private static byte[] Tag(byte[] bytes) => HMACSHA256.HashData(bytes.AsSpan(0,KeyBytes),bytes.AsSpan(KeyBytes));

    private static void VerifyTag(byte[] bytes,string commitment)
    {
        if (!CryptographicOperations.FixedTimeEquals(Tag(bytes),Convert.FromHexString(commitment)))
            throw new InvalidDataException("Provider custody version differs from its approved commitment.");
    }

    internal static void Verify(string directory, Guid version, string commitment, string provider, string binding)
    {
        var bytes = Load(directory,version);
        try
        {
            VerifyTag(bytes,commitment);
            var value = JsonSerializer.Deserialize<GatewayInferenceProvider.Credential>(bytes.AsSpan(KeyBytes), QualifiedGateway.Json);
            if (value==null || value.Provider!=provider || value.Endpoint==null || value.CertificateSha256==null ||
                QualifiedGateway.CredentialBinding(provider,value.Endpoint,value.CertificateSha256)!=binding ||
                !GatewayInferenceProvider.ValidToken(value.Token))
                throw new InvalidDataException("Private gateway credential differs from the selected provider and recipient.");
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static string Open(string directory, Guid version, string commitment)
    {
        var bytes = Load(directory,version);
        try
        {
            VerifyTag(bytes,commitment);
            return new UTF8Encoding(false,true).GetString(bytes,KeyBytes,bytes.Length-KeyBytes);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static int Run(string[] args)
    {
        try
        {
            if (args is ["verify-active",var root,var marker,var pin,var manifest,var provider,var selected] &&
                Guid.TryParseExact(selected,"D",out var expected) && expected!=Guid.Empty)
            {
                var epoch=new Orchestrix.Worker.Management.CredentialEpochFence(marker,pin);
                new ProviderEpochCredentials(epoch,manifest,root).VerifySelected(provider,expected);
                Console.WriteLine("provider-custody-version-verified");
                return 0;
            }
            if (args is not [var action,var directory,var id] || !Guid.TryParseExact(id,"D",out var version) || version == Guid.Empty)
                throw new InvalidDataException();
            if (action == "stage" && Console.IsInputRedirected)
            {
                using var input = Console.OpenStandardInput();
                Console.WriteLine(Stage(directory,version,input));
            }
            else if (action == "inspect")
            {
                var bytes = Load(directory,version);
                try { Console.WriteLine(Convert.ToHexStringLower(Tag(bytes))); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            else throw new InvalidDataException();
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or InvalidOperationException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Console.Error.WriteLine("Private provider credential version refused.");
            return 2;
        }
    }
}
