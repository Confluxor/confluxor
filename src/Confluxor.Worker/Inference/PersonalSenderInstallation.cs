using System.Runtime.Versioning;
using System.Text;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

/// <summary>Binds a personal sender to a prepared macOS installation. A sender under its own account also needs
/// <see cref="PersonalSenderService"/>.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed record PersonalSenderInstallation(Guid Deployment, string? Profile)
{
    internal static bool Allows(DedicatedProviderSender.Configuration sender,
        PersonalSenderInstallation? receiver, string directory, PersonalSenderService? service = null)
    {
        // The installer's settings select the form with three accounts. Without them, today's rules below apply unchanged.
        if (service is not null)
            return OperatingSystem.IsMacOS() && service.Permits(sender, receiver, directory, PosixPrivateStorage.User);

        if (sender.SenderUid == 0 || sender.WorkerUid == 0 || sender.SenderUid != PosixPrivateStorage.User ||
            sender.PersonalInstallation != receiver)
            return false;

        if (receiver is null)
            return sender.SenderUid != sender.WorkerUid;

        if (!OperatingSystem.IsMacOS() || !sender.RequireCommittedHandoff ||
            sender.SenderUid != sender.WorkerUid || receiver.Deployment == Guid.Empty)
            return false;

        return receiver.MatchesInstallation(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), directory);
    }

    internal static bool ValidProfile(string? profile) => profile is null || !(profile.Length is < 1 or > 32 ||
        profile[0] is < 'a' or > 'z' || profile.EndsWith('-') ||
        profile.Contains("--", StringComparison.Ordinal) ||
        profile.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')));

    internal bool MatchesInstallation(string home, string directory)
    {
        if (!Path.IsPathFullyQualified(home) || Deployment == Guid.Empty)
            return false;

        var profile = Profile;
        if (!ValidProfile(profile))
            return false;

        var installation = profile is null ? Path.Combine(home, ".confluxor-local") :
            Path.Combine(home, ".confluxor-local-profiles", profile);
        var engineering = Path.Combine(installation, "profile", "engineering");
        if (!Path.IsPathFullyQualified(directory) || Path.GetFullPath(directory) != directory ||
            !directory.StartsWith(engineering + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return false;

        using var root = PosixPrivateStorage.OpenDirectory(installation);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        var expected = profile is null ? $"{Deployment:D}" :
            $"named-v1:{profile}:{Deployment:D}";
        var marker = DedicatedProviderSender.Read(root, "installation", 128);
        return marker.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(expected + "\n")) ||
            marker.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(expected));
    }
}
