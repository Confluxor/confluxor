using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>
/// The installer's settings for a personal sender that runs under its own hidden account. The owner, the sender and the
/// guard are three different accounts, and the sender's folder does not depend on the owner's home folder. Only an
/// administrator can change the file, so none of the three can name itself as another. It holds nothing secret.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed record PersonalSenderService(int Version, string Purpose, Guid Deployment, string? Profile, uint OwnerUserId,
    uint SenderUserId, uint GuardUserId, string SenderDirectory, string GuardSocketDirectory)
{
    internal const string ExpectedPurpose = "confluxor-personal-sender-service-v1";
    internal const string GuardSocketName = "guard.sock";
    private const int MaximumBytes = 4096;
    private const int MaximumSocketPathBytes = 103; // macOS keeps 104 bytes, including the end mark.

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true
    };

    internal string GuardSocket => Path.Combine(GuardSocketDirectory, GuardSocketName);

    internal bool Valid => Version == 1 && Purpose == ExpectedPurpose && Deployment != Guid.Empty &&
        PersonalSenderInstallation.ValidProfile(Profile) &&
        Account(OwnerUserId) && Account(SenderUserId) && Account(GuardUserId) &&
        OwnerUserId != SenderUserId && OwnerUserId != GuardUserId && SenderUserId != GuardUserId &&
        PostgreSqlMountedCredential.ValidDirectory(SenderDirectory) && PostgreSqlMountedCredential.ValidDirectory(GuardSocketDirectory) &&
        !PosixPrivateStorage.DirectoryTreesOverlap(SenderDirectory, GuardSocketDirectory) &&
        Encoding.UTF8.GetByteCount(GuardSocket) <= MaximumSocketPathBytes;

    /// <summary>Reads the settings, or throws when anyone except the installer could have written them. The installer is
    /// root. Only the offline checks name another account.</summary>
    internal static PersonalSenderService Load(string path, uint installer = 0)
    {
        try
        {
            return JsonSerializer.Deserialize<PersonalSenderService>(PosixPrivateStorage.ReadInstallerFile(path, MaximumBytes, installer), Json)
                is { Valid: true } settings ? settings : throw Refused();
        }
        catch (JsonException) { throw Refused(); }
    }

    /// <summary>Whether this program, its configuration and its folder are the ones that the installer named.</summary>
    internal bool Permits(DedicatedProviderSender.Configuration sender, PersonalSenderInstallation? receiver, string directory, uint user) =>
        Valid && receiver == new PersonalSenderInstallation(Deployment, Profile) && sender.PersonalInstallation == receiver &&
        sender.RequireCommittedHandoff && user == SenderUserId && sender.SenderUid == SenderUserId && sender.WorkerUid == OwnerUserId &&
        directory == SenderDirectory;

    // 0 is root. The highest values are macOS's shared accounts, such as nobody (-2).
    private static bool Account(uint user) => user is > 0 and <= int.MaxValue;

    private static InvalidDataException Refused() => new("The personal sender's installed settings are unavailable or invalid.");
}
