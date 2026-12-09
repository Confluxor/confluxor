using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

internal static partial class WorkspaceNameConfiguration
{
    internal sealed record Manifest([property: JsonRequired] int Version, [property: JsonRequired] Guid Deployment,
        [property: JsonRequired] bool ManagePersonal, [property: JsonRequired] WorkspaceNameEnrollment[] Workspaces);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Manifest))]
    private sealed partial class WorkspaceNamePolicyJson : JsonSerializerContext;

    private static byte[] ReadBytes(string file)
    {
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(file) : PosixPrivateStorage.OpenDeploymentFile(file);
        if (input.Length is < 1 or > 524288) throw new InvalidDataException("Invalid workspace ownership file size.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Workspace ownership changed during read.");
        return bytes;
    }

    private static (Manifest Value, string Digest) Declaration(string file, Guid deployment)
    {
        var bytes = ReadBytes(file);
        var value = JsonSerializer.Deserialize(bytes, WorkspaceNamePolicyJson.Default.Manifest);
        if (value is not { Version: 1, Workspaces: not null } || value.Deployment != deployment || deployment == Guid.Empty)
            throw new InvalidDataException("Invalid workspace name declaration.");
        return (value, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    // This path is the installation's naming authority. All processes for the deployment share
    // it. Staging file bytes never advances authority. Only the exclusive activation publishes it.
    private static string Gate(string file) => file + ".workspace-names-v1";

    internal static Guid Activate(string file, Guid deployment, string expected, string approved)
    {
        var gate = Gate(file);
        using var lease = InstallationGrantActivation.Hold(gate, writer: true);
        return InstallationGrantActivation.ActivateLocked(gate, deployment, null, expected, approved, () =>
        {
            var declaration = Declaration(file, deployment);
            _ = new WorkspaceNamePolicy(deployment, declaration.Digest, declaration.Value.ManagePersonal,
                declaration.Value.Workspaces, () => false, () => null);
            return declaration.Digest;
        });
    }

    internal static WorkspaceNamePolicy? Read(Func<string, string?> environment, Guid? deployment)
    {
        var file = environment("ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_FILE");
        var pin = environment("ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_SHA256");
        if (file == null && pin == null) return null;
        if (file == null || !Path.IsPathFullyQualified(file) || deployment is null || !WorkspaceNamePolicy.IsDigest(pin))
            throw new InvalidDataException("Workspace name ownership requires a pinned deployment file.");
        var gate = Gate(file);
        using var startup = InstallationGrantActivation.Hold(gate, writer: false);
        var declaration = Declaration(file, deployment.Value);
        var active = InstallationGrantActivation.Active(gate, deployment.Value);
        if (active == null || active.Revision != pin || declaration.Digest != pin)
            throw new InvalidDataException("Workspace name ownership differs from the activated declaration.");

        var revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"workspace-names-v1\n{deployment:D}\n{active.Id:D}\n{pin}")));
        var retired = 0;
        bool Current()
        {
            if (Volatile.Read(ref retired) != 0) return false;
            try
            {
                if (InstallationGrantActivation.Active(gate, deployment.Value) == active &&
                    Convert.ToHexStringLower(SHA256.HashData(ReadBytes(file))) == pin)
                    return Volatile.Read(ref retired) == 0;
            }
            catch (Exception error) when (Refusal(error)) { }
            Interlocked.Exchange(ref retired, 1);
            return false;
        }
        IDisposable? Hold()
        {
            IDisposable lease;
            try { lease = InstallationGrantActivation.Hold(gate, writer: false); }
            catch (Exception error) when (Refusal(error)) { return null; }
            if (Current()) return lease;
            lease.Dispose();
            return null;
        }
        return new(deployment.Value, revision, declaration.Value.ManagePersonal, declaration.Value.Workspaces, Current, Hold);
    }

    private static bool Refusal(Exception error) =>
        error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException or ArgumentException;

    internal static int Run(string[] args)
    {
        try
        {
            if (args is not ["activate",var file,var id,var prior,var pin] || !Guid.TryParseExact(id, "D", out var deployment))
                throw new InvalidDataException();
            Console.WriteLine(Activate(file,deployment,prior,pin).ToString("D"));
            return 0;
        }
        catch(Exception error) when(Refusal(error))
        {
            Console.Error.WriteLine("Workspace name activation refused. Check deployment custody, previous receipt, approved digest and active handoffs.");
            return 2;
        }
    }
}
