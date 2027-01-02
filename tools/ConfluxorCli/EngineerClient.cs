using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Confluxor.Clients;

namespace Confluxor.Cli;

/// <summary>Optional API client. Policy, authority and persistence remain on the server.</summary>
public sealed class EngineerClient(HttpClient http, Uri origin, TextWriter output, bool privateLoopback = false)
{
    public const int MaximumBytes = 1024 * 1024;
    private const int MaximumCandidateExportBytes = 13 * MaximumBytes;
    internal static readonly TimeSpan ExtendedOperationDeadline = TimeSpan.FromSeconds(150);
    private string? bearer;
    private Guid workspace;
    private long generation;
    public bool IsSignedIn => bearer is not null;
    public Guid Workspace => workspace;

    public static bool ValidOrigin(Uri uri) => PublicClientSignIn.IsHttps(uri) && uri.AbsolutePath == "/";

    internal static bool AllowsWorkspaceFreeCommand(ReadOnlySpan<string> args, bool includeTrailingOptions = false)
    {
        if (includeTrailingOptions)
        {
            if (TryReadPoll(args, out _)) args = args[..^2];
            while (HasPaginationSuffix(args)) args = args[..^2];
        }

        return args is
            ["platform", "allocation" or "plan" or "lifecycle" or "maintenance" or "stage" or "activate" or "rollback" or "engineering" or
                "ceiling" or "billing-reconcile" or "recovery-receipt" or "create-workspace" or "models" or "models-receipt" or
                "model-qualification" or "provider-config" or "provider-registration" or "routing" or "execution" or
                "telemetry-profile" or "credential" or "credentials" or "validate-credential" or "verify-credential-custody", ..] or
            ["bootstrap", "status" or "personal-workspace", ..] or
            ["workspace", "list"] or ["observe", "exception-history", ..] or
            ["platform", "finance", "personal-capacity"] or
            ["platform", "capabilities" or "configuration" or "observability" or "infrastructure" or "runtime" or "queue" or
                "trust" or "incidents" or "providers" or "finance" or "governance" or "governance-rules" or
                "governance-decisions" or "governance-exceptions" or "telemetry-deliveries" or "quality" or "drift"];
    }

    private static bool TryReadPoll(ReadOnlySpan<string> args, out int count)
    {
        count = 0;
        return args.Length > 2 && args[^2] == "--poll" && int.TryParse(args[^1], out count) && count is >= 1 and <= 20;
    }

    private static bool HasPaginationSuffix(ReadOnlySpan<string> args) =>
        args.Length >= 4 && args[^2] is "--after" or "--limit" or "--after-version" or "--before";

    public void SignIn(string token)
    {
        if (!ValidOrigin(origin) || token.Length is < 1 or > 8185 || token.Any(char.IsWhiteSpace) || token.Any(char.IsControl))
            throw new ArgumentException("Invalid client session.");
        Logout();
        bearer = token;
    }
    public void Logout() { Interlocked.Increment(ref generation); bearer = null; workspace = Guid.Empty; }

    public async Task<bool> SelectWorkspaceAsync(Guid selected, CancellationToken cancellationToken = default)
    {
        var selectionGeneration = Interlocked.Increment(ref generation);
        workspace = Guid.Empty;
        if (selected == Guid.Empty || bearer is null) return false;
        try
        {
            var response = await Send(HttpMethod.Get, $"api/v1/workspaces/{selected:D}/membership", null, cancellationToken);
            if (response.Code != 200 || selectionGeneration != Volatile.Read(ref generation)) return false;
            workspace = selected;
            return true;
        }
        catch (InvalidOperationException) when (selectionGeneration != Volatile.Read(ref generation))
        { return false; }
    }

    public async Task<int> ExecuteAsync(string[] args, bool machine, bool json,
        Func<string, Task<string?>>? confirm = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (args is ["logout"]) { Logout(); return Emit("signed-out", 0, null, json); }
            if (bearer is null) return Emit("sign-in-required", 401, null, json);
            if (args is ["workspace", var selected] && Id(selected, out var selectedId))
            {
                // Clear selection before validating the replacement. No response cache survives selection.
                var selectionGeneration = Interlocked.Increment(ref generation);
                workspace = Guid.Empty;
                var selection = await Send(HttpMethod.Get, $"api/v1/workspaces/{selectedId:D}/membership", null, cancellationToken);
                if (selectionGeneration != Volatile.Read(ref generation)) return Emit("session-changed", 409, null, json);
                if (selection.Code == 200) workspace = selectedId;
                return Emit(selection.Status, selection.Code, selection.Data, json);
            }
            var commandGeneration = Volatile.Read(ref generation);
            var commandWorkspace = workspace;
            var root = $"api/v1/workspaces/{commandWorkspace:D}";
            string path;
            Guid? teamWorkspaceOperation = null;
            WorkspaceDelegationCommand.Receipt? expectedDelegation = null;
            Func<JsonElement?, bool>? expectedWorkspaceResponse = null;
            var method = HttpMethod.Get;
            byte[]? body = null;
            var poll = 1;
            if (TryReadPoll(args, out var count))
            { poll = count; args = args[..^2]; }
            var paging = new List<string>();
            string? beforeGovernance = null;
            int? requestedPageSize = null;
            while (args is not ["project", "create" or "set-member" or "save-profile", ..] &&
                args is not ["run", "intent", ..] && HasPaginationSuffix(args))
            {
                var name = args[^2]; var value = args[^1];
                if (name == "--before")
                {
                    if (beforeGovernance != null || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
                        out var before) || before <= 0)
                        return Emit("invalid-pagination", 400, null, json);
                    beforeGovernance = before.ToString(CultureInfo.InvariantCulture);
                    args = args[..^2];
                    continue;
                }
                var field = name=="--after-version" ? "afterVersion" : name[2..];
                if (name=="--after-version" && !long.TryParse(value,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _) ||
                    name == "--after" && !Id(value, out _) || name == "--limit" &&
                    (!int.TryParse(value, out var pageSize) || pageSize is < 1 or > 100 || args is ["observe", "run-governance", ..] && pageSize > 25) ||
                    paging.Any(item => item.StartsWith(field + "=", StringComparison.Ordinal)))
                    return Emit("invalid-pagination", 400, null, json);
                if (name == "--limit") requestedPageSize = int.Parse(value, CultureInfo.InvariantCulture);
                paging.Add(field + "=" + Uri.EscapeDataString(value)); args = args[..^2];
            }
            if (commandWorkspace == Guid.Empty && !AllowsWorkspaceFreeCommand(args))
                return Emit("workspace-required", 400, null, json);
            if (beforeGovernance != null && args is not ["platform", "governance" or "governance-decisions"])
                return Emit("invalid-pagination", 400, null, json);
            var runEvents=args is ["run","history",_,_];
            if (paging.Any(item=>item.StartsWith("afterVersion=",StringComparison.Ordinal) && !runEvents ||
                item.StartsWith("after=",StringComparison.Ordinal) && runEvents)) return Emit("invalid-pagination",400,null,json);
            if (paging.Count > 0 && !runEvents && args is not ["observe","run-governance",_,_] and not ["platform", "finance"] and not ["workspace", "list"] and not ["project" or "task", "list"] and not ["project", "members" or "profiles", _] and not ["run", "history", _] and not ["questions", "list"] and not ["recovery", "list"])
                return Emit("invalid-pagination", 400, null, json);
            switch (args)
            {
                case ["bootstrap", "status"]:
                    path = "api/v1/bootstrap/status"; break;
                case ["bootstrap", "personal-workspace", var operation, var owner, var name]
                    when Id(operation, out var operationId) && Id(owner, out var ownerId) && name.Length is > 0 and <= 128:
                    method = HttpMethod.Post;
                    path = "api/v1/bootstrap/personal-workspace";
                    using (var payload = new MemoryStream())
                    {
                        using (var writer = new Utf8JsonWriter(payload))
                        {
                            writer.WriteStartObject();
                            writer.WriteString("operation", operationId);
                            writer.WriteNumber("expectedRevision", 0);
                            writer.WriteString("expectedOwner", ownerId);
                            writer.WriteString("displayName", name);
                            writer.WriteEndObject();
                        }
                        body = payload.ToArray();
                    }
                    break;
                case ["platform", "plan", var revision, var admission, var dispatch, var publication, .. var disabled]:
                    body = StopPolicyPlan.Encode(revision, admission, dispatch, publication, disabled);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/configuration/plan";
                    break;
                case ["platform", "routing" or "execution"]:
                    path = $"api/v1/configuration/installation/{args[1]}/engineering"; break;
                case ["platform", "qualification", "start" or "status", var qualificationOperation]
                    when Id(qualificationOperation, out var qualificationId):
                    path = $"api/v1/platform/personal-qualification/{qualificationId:D}";
                    if (args[2] == "start") method = HttpMethod.Post;
                    break;
                case ["platform", "routing" or "execution", "declare", var change, var ledger, var approval, var baseline, var destination]:
                    body = EngineeringRoutingCommand.Encode(change, ledger, approval, baseline, destination);
                    method = HttpMethod.Post;
                    path = $"api/v1/configuration/installation/{args[1]}/engineering/declare"; break;
                case ["platform", "routing" or "execution", "activate", var change, var ledger, var approval, var baseline, var destination,
                    var declaration, var sourceVersion]:
                    body = EngineeringRoutingCommand.Encode(change, ledger, approval, baseline, destination, declaration, sourceVersion);
                    method = HttpMethod.Post;
                    path = $"api/v1/configuration/installation/{args[1]}/engineering/activate"; break;
                case ["platform", "provider-registration"]:
                    path = "api/v1/platform/provider-registrations"; break;
                case ["platform", "provider-registration", "declare", var change, var ledger, var approval, var baseline,
                    var alias, var transition, var destination]:
                    body = ProviderRegistrationCommand.Encode(change, ledger, approval, baseline, alias, transition, destination);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/provider-registrations/declare"; break;
                case ["platform", "provider-registration", "activate", var change, var ledger, var approval, var baseline,
                    var alias, var transition, var destination, var declaration, var sourceVersion]:
                    body = ProviderRegistrationCommand.Encode(change, ledger, approval, baseline, alias, transition, destination,
                        declaration, sourceVersion);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/provider-registrations/activate"; break;
                case ["platform", "provider-config"]:
                    path = "api/v1/platform/provider-configuration"; break;
                case ["platform", "provider-config", "input-limits"]:
                    path = SubscriptionInputLimitCommand.InstallationPath;
                    expectedWorkspaceResponse = SubscriptionInputLimitCommand.ReadInstallation;
                    break;
                case ["platform", "provider-config", "input-limits", "set", var operation, var revision, var provider, var words, var bytes]:
                    path = SubscriptionInputLimitCommand.InstallationPath;
                    body = SubscriptionInputLimitCommand.Installation(operation, revision, provider, words, bytes, out expectedWorkspaceResponse);
                    method = HttpMethod.Post;
                    break;
                case ["platform", "provider-config", "plan", var version, var inventory, var generation]:
                    body = StopPolicyPlan.ProviderConfiguration(null, version, inventory, generation, null);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/provider-configuration/plan"; break;
                case ["platform", "provider-config", "stage", var op, var version, var inventory, var generation, var proof]:
                    body = StopPolicyPlan.ProviderConfiguration(op, version, inventory, generation, proof);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/provider-configuration/stage"; break;
                case ["platform", "provider-config", "activate" or "rollback", var op, var version, var inventory, var source]:
                    body = StopPolicyPlan.EngineeringGeneration(args[2], op, version, inventory, source);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/provider-configuration/" + args[2]; break;
                case ["platform", "telemetry-profile"]:
                    path = "api/v1/configuration/installation/telemetry/operations"; break;
                case ["platform", "telemetry-profile", "stage" or "activate" or "rollback", var op, var expectedVersion, var inventory, var target]:
                    body = StopPolicyPlan.EngineeringGeneration(args[2], op, expectedVersion, inventory, target);
                    method = HttpMethod.Post;
                    path = "api/v1/configuration/installation/telemetry/operations/" + args[2]; break;
                case ["platform", "engineering", "generations"]:
                    path = "api/v1/platform/engineering/generations"; break;
                case ["platform", "engineering", "stage" or "activate" or "rollback", var op, var expectedVersion, var inventory, var target]:
                    body = StopPolicyPlan.EngineeringGeneration(args[2], op, expectedVersion, inventory, target);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/engineering/" + args[2]; break;
                case ["platform", "recovery-receipt", var scope, var recoveryJob, var terminal, var recoveryVersion]
                    when Id(scope, out var recoveryWorkspace) && Id(recoveryJob, out var jobRef) && Id(terminal, out var terminalRef) &&
                        long.TryParse(recoveryVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                            out var sourceVersion) && sourceVersion > 0:
                    path = FormattableString.Invariant($"api/v1/platform/recovery/receipts?workspace={recoveryWorkspace:D}&job={jobRef:D}&receipt={terminalRef:D}&version={sourceVersion}");
                    break;
                case ["platform", "billing-reconcile", var tenant, var billedJob, var receipt, var expected]
                    when Id(tenant,out var tenantId) && Id(billedJob,out var jobId) && Id(receipt,out var dispatchId) &&
                        long.TryParse(expected,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var caseVersion) && caseVersion > 0:
                    using (var payload = new MemoryStream())
                    {
                        using (var writer = new Utf8JsonWriter(payload))
                        {
                            writer.WriteStartObject();
                            writer.WriteNumber("version", 1);
                            writer.WriteString("operation", dispatchId);
                            writer.WriteString("workspace", tenantId);
                            writer.WriteString("job", jobId);
                            writer.WriteString("receipt", dispatchId);
                            writer.WriteNumber("expectedVersion", caseVersion);
                            writer.WriteString("reason", "terminal-receipt");
                            writer.WriteEndObject();
                        }
                        body = payload.ToArray();
                    }
                    method = HttpMethod.Post;
                    path = "api/v1/platform/billing/reconciliation";
                    break;
                case ["platform", "create-workspace", var operation, var expectedGrant, var displayName]
                    when Id(operation, out var creationId) && expectedGrant.Length == 64 &&
                        expectedGrant.All(char.IsAsciiHexDigitLower) && displayName.Length is > 0 and <= 128:
                    teamWorkspaceOperation = creationId;
                    using (var payload = new MemoryStream())
                    {
                        using (var writer = new Utf8JsonWriter(payload))
                        {
                            writer.WriteStartObject();
                            writer.WriteNumber("version", 1);
                            writer.WriteString("operation", creationId);
                            writer.WriteString("action", "create");
                            writer.WriteNumber("expectedRevision", 0);
                            writer.WriteString("expectedGrantRevision", expectedGrant);
                            writer.WriteString("displayName", displayName);
                            writer.WriteEndObject();
                        }
                        body = payload.ToArray();
                    }
                    method = HttpMethod.Post;
                    path = "api/v1/platform/workspaces/changes";
                    break;
                case ["platform", "ceiling", var op, var account, var expectedVersion, var amount]:
                    body = FundingCeiling.Encode(op, account, expectedVersion, amount);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/finance/ceiling"; break;
                case ["platform", "lifecycle"]:
                    path = "api/v1/platform/configuration/lifecycle"; break;
                case ["platform", "maintenance", "status"]:
                    path = "api/v1/platform/configuration/maintenance"; break;
                case ["platform", "maintenance", "begin" or "end", var op, var expectedEpoch]
                    when Id(op, out var maintenanceOperation) &&
                        long.TryParse(expectedEpoch, System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out var epoch):
                    using (var payload = new MemoryStream())
                    {
                        using (var writer = new Utf8JsonWriter(payload))
                        {
                            writer.WriteStartObject();
                            writer.WriteNumber("version", 1);
                            writer.WriteString("operation", maintenanceOperation);
                            writer.WriteNumber("expectedEpoch", epoch);
                            writer.WriteBoolean("enabled", args[2] == "begin");
                            writer.WriteEndObject();
                        }
                        body = payload.ToArray();
                    }
                    method = HttpMethod.Post;
                    path = "api/v1/platform/configuration/maintenance"; break;
                case ["platform", "stage", var op, var expectedVersion, var expectedBase, .. var proposed]:
                    body = StopPolicyPlan.Transition(op, expectedVersion, expectedBase, "0", proposed);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/configuration/stage"; break;
                case ["platform", "activate" or "rollback", var op, var expectedVersion, var expectedBase, var sourceVersion]:
                    body = StopPolicyPlan.Transition(op, expectedVersion, expectedBase, sourceVersion, null);
                    method = HttpMethod.Post;
                    path = "api/v1/platform/configuration/" + args[1]; break;
                case ["platform","credentials"]:
                    path="api/v1/platform/credential-references"; break;
                case ["platform","credential",var reference] when IsReceipt(reference):
                    path=$"api/v1/platform/credential-references/{reference}"; break;
                case ["platform","validate-credential" or "verify-credential-custody",var op,var reference,var version,var receipt] when
                    Id(op,out var operation) && Id(version,out var credentialVersion) && IsReceipt(reference) && IsReceipt(receipt):
                    method=HttpMethod.Post;
                    path=$"api/v1/platform/credential-references/{reference}/" +
                        (args[1] == "verify-credential-custody" ? "custody-verification" : "operations");
                    using(var stream=new MemoryStream())
                    {
                        using(var writer=new Utf8JsonWriter(stream))
                        {
                            writer.WriteStartObject();
                            writer.WriteString("operation",operation);
                            writer.WriteString("action", args[1] == "verify-credential-custody" ? "validate-custody" : "validate-selection");
                            writer.WriteString("expectedVersion",credentialVersion);
                            writer.WriteString("expectedReceipt",receipt);
                            writer.WriteEndObject();
                        }
                        body=stream.ToArray();
                    }
                    break;
                case ["platform", "models" or "models-receipt", var provider] when provider.Length is > 0 and <= 80 &&
                    char.IsAsciiLetterOrDigit(provider[0]) && provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'):
                    method = HttpMethod.Post;
                    path = $"api/v1/platform/providers/{provider}/models" + (args[1] == "models-receipt" ? "/receipt" : null); break;
                case ["platform", "allocation", "metered" or "prepaid", .. var allocationArgs]:
                    path = "api/v1/configuration/installation/funding/" + args[2];
                    if (allocationArgs.Length != 0)
                    {
                        body = FundingAllocation.Encode(allocationArgs);
                        method = HttpMethod.Post;
                    }
                    break;
                case ["platform", "model-qualification", var provider] when provider.Length is > 0 and <= 128 &&
                    char.IsAsciiLetterOrDigit(provider[0]) && provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '/'):
                    path = "api/v1/platform/providers/model-qualification?provider=" + Uri.EscapeDataString(provider); break;
                case ["platform", "capabilities"]:
                    path = "api/v1/session/capabilities"; break;
                case ["platform", "governance-decisions" or "governance-exceptions"]:
                    path = "api/v1/platform/governance/" + (args[1] == "governance-decisions" ? "decisions" : "exceptions");
                    break;
                case ["platform", ("quality" or "drift") and var evaluation]:
                    path = "api/v1/platform/observability/" + evaluation;
                    break;
                case ["platform", "telemetry-deliveries"]:
                    path = "api/v1/platform/observability/deliveries";
                    break;
                case ["platform", "governance-rules"]:
                    path = "api/v1/platform/governance/rules"; break;
                case ["platform", "incidents"]:
                    path = "api/v1/platform/observability/incidents"; break;
                case ["platform", "finance", "personal-capacity"]:
                    path = "api/v1/platform/finance/personal-capacity";
                    break;
                case ["platform", "configuration" or "observability" or "infrastructure" or "runtime" or "queue" or "trust" or "providers" or "finance" or "governance"]:
                    path = $"api/v1/platform/{args[1]}"; break;
                case ["workspace", "allowance", var allocation, var funding, var limit, var opening]
                    when Id(allocation, out var allocationId) && funding is "MeteredMonetary" or "PrepaidMonetaryCredit":
                    const decimal maximumAllowance = 1_000_000_000_000m;
                    var ceiling = FundingCeiling.ParseUsd(limit, maximumAllowance);
                    FundingCeiling.ParseUsd(opening, ceiling);
                    method = HttpMethod.Put;
                    path = $"{root}/funding-allowances/{allocationId:D}?funding={funding}&limitUsd={limit}&openingConsumedUsd={opening}";
                    break;
                case ["workspace","rename",var op,var expected,var policy,var name]:
                    body=WorkspaceDisplayName.Encode(op,expected,policy,name);
                    method=HttpMethod.Post; path=root+"/settings/display-name"; break;
                case ["observe", "run-incidents", var incidentTask, var incidentRun]
                    when Id(incidentTask, out var incidentTaskId) && Id(incidentRun, out var incidentRunId):
                    path = root + $"/self/incidents?task={incidentTaskId:D}&run={incidentRunId:D}";
                    break;
                case ["observe","run-unresolved",var caseTask,var caseRun] when Id(caseTask,out var taskId) && Id(caseRun,out var runId):
                    path=root+$"/self/unresolved?task={taskId:D}&run={runId:D}";
                    break;
                case ["observe", "run-provider-evidence", var evidenceTask, var evidenceRun]
                    when Id(evidenceTask, out var et) && Id(evidenceRun, out var er):
                    path = root + $"/self/provider-evidence?task={et:D}&run={er:D}";
                    break;
                case ["observe", "exception-history", var exceptionWorkspace, var exceptionGrant, .. var continuation]
                    when Id(exceptionWorkspace, out var historyWorkspace) && Id(exceptionGrant, out var historyGrant) &&
                         (continuation.Length == 0 || continuation.Length == 1 && ExceptionHistoryCursor(continuation[0])):
                    path = $"api/v1/workspaces/{historyWorkspace:D}/governance/exception-history/{historyGrant:D}";
                    if (continuation.Length == 1) path += "?after=" + Uri.EscapeDataString(continuation[0]);
                    expectedWorkspaceResponse = data =>
                    {
                        try { return ValidExceptionHistory(data, historyWorkspace, historyGrant); }
                        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or FormatException)
                        { return false; }
                    };
                    break;
                case ["observe","run-governance",var governanceTask,var governanceRun] when Id(governanceTask,out var gt) && Id(governanceRun,out var gr):
                    path = root+"/self/governance?task="+gt.ToString("D")+"&run="+gr.ToString("D");
                    if (paging.Count>0) { path+="&"+string.Join("&",paging);paging.Clear(); }
                    break;
                case ["workspace", "delegated-providers"]:
                    path = root + "/delegations/provider-eligibility";
                    break;
                case ["workspace", "provider-delegation", var target] when Id(target, out var delegatedPrincipal):
                    path = root + $"/delegations/{delegatedPrincipal:D}";
                    break;
                case ["workspace", "change-provider-delegation", var delegatedOp, var recipient, var previous, var grantRevision,
                      var disposition, .. var expiry]:
                    path = root + "/delegations/changes";
                    body = WorkspaceDelegationCommand.Encode(workspace, delegatedOp, recipient, previous, grantRevision, disposition, expiry, out expectedDelegation);
                    method = HttpMethod.Post;
                    break;
                case ["workspace", "routing-policy"]:
                    path = $"api/v1/configuration/workspaces/{workspace:D}/providers/routing";
                    break;
                case ["workspace", "restrict-routing", var routeOperation, var routeRevision, var routeInstallation,
                    var maximumFallbacks, var routeProviders, var routeFunding, .. var modelRefs]:
                    body = WorkspacePolicyCommand.Routing(workspace, routeOperation, routeRevision, routeInstallation,
                        maximumFallbacks, routeProviders, routeFunding, modelRefs, out expectedWorkspaceResponse);
                    method = HttpMethod.Post;
                    path = $"api/v1/configuration/workspaces/{workspace:D}/providers/routing";
                    break;
                case ["workspace", "governance-delegation", var governancePrincipal, var governanceRule]
                    when Id(governancePrincipal, out var governanceRecipient) && Id(governanceRule, out var ruleId):
                    path = root + $"/governance/delegations/{governanceRecipient:D}/{ruleId:D}";
                    break;
                case ["workspace", "set-governance-delegation", var policyPrincipal, var policyRule, var governanceOperation,
                    var governanceRevision, var outerRevision, var policyVersion, var policyDigest, var governanceState, .. var governanceExpiry]
                    when Id(policyPrincipal, out var targetMember) && Id(policyRule, out var incidentRule):
                    path = root + $"/governance/delegations/{targetMember:D}/{incidentRule:D}";
                    body = WorkspacePolicyCommand.Governance(workspace, targetMember, incidentRule, governanceOperation,
                        governanceRevision, outerRevision, policyVersion, policyDigest, governanceState, governanceExpiry, out expectedWorkspaceResponse);
                    method = HttpMethod.Post;
                    break;
                case ["workspace", "governance-evidence", var evidenceRule, var evidenceVersion]
                    when Id(evidenceRule, out var verifiedRule) && WorkspacePolicyCommand.PolicyVersion(evidenceVersion, out var verifiedVersion):
                    path = root + $"/governance/evidence/{verifiedRule:D}/{verifiedVersion}";
                    break;
                case ["workspace", "providers"]:
                    path = $"api/v1/configuration/workspaces/{workspace:D}/providers/eligibility";
                    break;
                case ["workspace", "provider-input-limits", var operation, var revision, var installation, var effective, .. var limits]:
                    path = $"api/v1/configuration/workspaces/{workspace:D}/providers/eligibility";
                    body = SubscriptionInputLimitCommand.Workspace(workspace, operation, revision, installation, effective, limits, out expectedWorkspaceResponse);
                    method = HttpMethod.Post;
                    break;
                case ["workspace", "restrict-providers", var providerOperation, var providerRevision, var installationRevision, .. var providers]:
                    body = WorkspaceProviderCommand.Encode(providerOperation, providerRevision, installationRevision, providers);
                    method = HttpMethod.Post;
                    path = $"api/v1/configuration/workspaces/{workspace:D}/providers/eligibility";
                    break;
                case ["workspace", "settings"]:
                    path = root + "/settings"; break;
                case ["workspace", "list"]:
                    path = "api/v1/session/workspaces"; break;
                case ["project", "list"]:
                    path = root + "/projects";
                    expectedWorkspaceResponse = data => ValidProjectPage(data, commandWorkspace);
                    break;
                case ["project", "create", ("personal" or "shared") and var visibility, var projectName, var operationArg]
                    when ValidProjectName(projectName) && Id(operationArg, out var projectOperation):
                {
                    method = HttpMethod.Post;
                    path = root + "/projects";
                    using var payload = new MemoryStream();
                    using (var writer = new Utf8JsonWriter(payload))
                    {
                        writer.WriteStartObject();
                        writer.WriteString("operation", projectOperation);
                        writer.WriteString("name", projectName);
                        writer.WriteString("visibility", visibility);
                        writer.WriteEndObject();
                    }
                    body = payload.ToArray();
                    expectedWorkspaceResponse = data => data is { } project &&
                        ValidProject(project, commandWorkspace, projectName, visibility);
                    break;
                }
                case ["project", ("members" or "profiles") and var collection, var projectArg]
                    when Id(projectArg, out var projectId):
                    path = root + $"/projects/{projectId:D}/{collection}";
                    expectedWorkspaceResponse = data => ValidProjectSettingsPage(data, collection, requestedPageSize ?? 50);
                    break;
                case ["project", "set-member", var targetProject, var targetPrincipal, ("grant" or "revoke") and var action,
                    var memberRevisionArg, var memberOperationArg]
                    when Id(targetProject, out var membershipProject) && Id(targetPrincipal, out var membershipPrincipal) &&
                         Id(memberOperationArg, out var membershipOperation) && ProjectRevision(memberRevisionArg, out var memberRevision):
                {
                    method = HttpMethod.Post;
                    path = root + $"/projects/{membershipProject:D}/members";
                    var active = action == "grant";
                    body = EncodeCommandBody(writer =>
                    {
                        writer.WriteString("principal", membershipPrincipal);
                        writer.WriteString("operation", membershipOperation);
                        writer.WriteNumber("expectedRevision", memberRevision);
                        writer.WriteBoolean("active", active);
                    });
                    expectedWorkspaceResponse = data => data is { } row &&
                        ValidProjectSetting(row, "members", membershipPrincipal, memberRevision + 1, active);
                    break;
                }
                case ["project", "save-profile", var targetProject, var profileArg, var profileRevisionArg, var profileName,
                    var policyArg, var profileOperationArg]
                    when Id(targetProject, out var profileProject) && Id(policyArg, out var policy) &&
                         Id(profileOperationArg, out var profileOperation) && ProjectRevision(profileRevisionArg, out var profileRevision) &&
                         ValidProjectName(profileName) && (profileRevision == 0 ? profileArg == "new" : Id(profileArg, out _)):
                {
                    var profile = profileRevision == 0 ? (Guid?)null : Guid.Parse(profileArg);
                    method = HttpMethod.Post;
                    path = root + $"/projects/{profileProject:D}/profiles";
                    body = EncodeCommandBody(writer =>
                    {
                        if (profile.HasValue) writer.WriteString("profile", profile.Value);
                        writer.WriteString("operation", profileOperation);
                        writer.WriteNumber("expectedRevision", profileRevision);
                        writer.WriteString("name", profileName);
                        writer.WriteString("policy", policy);
                    });
                    expectedWorkspaceResponse = data => data is { } row &&
                        ValidProjectSetting(row, "profiles", profile, profileRevision + 1, expectedName: profileName);
                    break;
                }
                case ["recovery", "list"]:
                    path = root + "/reconciliation"; break;
                case ["recovery", "resolve", var job, var dispatch, var revision] when Id(job, out _) && Id(dispatch, out _) &&
                    long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var receiptVersion) && receiptVersion > 0:
                    path = root + $"/reconciliation/{job}/receipts/{dispatch}?version={receiptVersion}";
                    method = HttpMethod.Post; break;
                case ["observe", var view, var start, var end] when view is "execution" or "financial" or "self-financial" or "quality" or "providers" &&
                    Day(start, out var from) && Day(end, out var until) && until.DayNumber - from.DayNumber is > 0 and <= 31:
                    path = root + $"/observability/{view}?from={start}&until={end}"; break;
                case ["observe", "run", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = root + $"/observability/tasks/{task}/runs/{run}"; break;
                case ["observe", "run", var task, var run, var cursor] when Id(task, out _) && Id(run, out _) &&
                    long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence):
                    path = root + $"/observability/tasks/{task}/runs/{run}?after={sequence}"; break;
                case ["observe", var kind] when kind is "incidents" or "policies":
                    path = root + $"/observability/{kind}"; break;
                case ["observe", "policy", var rule, var version] when Id(rule, out _) &&
                    int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var afterVersion) && afterVersion <= 1024:
                    path = root + $"/observability/policies/{rule}/versions?after={afterVersion}"; break;
                case ["observe", "incident", var rule] when Id(rule, out _):
                    path = root + $"/observability/incidents/{rule}/history"; break;
                case ["observe", "ack", var rule, var version] when Id(rule, out _) &&
                    long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var revision):
                    method = HttpMethod.Post; path = root + $"/observability/incidents/{rule}/ack?revision={revision}"; break;
                case ["task", "list"]: path = root + "/backlog"; break;
                case ["task", "show", var task] when Id(task, out _): path = root + $"/backlog/{task}"; break;
                // A workspace administrator re-confirms (or clears) a local assignment against the exact backlog revision.
                // The service rebinds it to the current issue revision; an edited issue otherwise leaves the task without an owner.
                case ["task", "assign", var assignedTask, var backlogRevision, var assignedOwner, .. var assignedDelegate]
                    when Id(assignedTask, out _) && BacklogRevision(backlogRevision) && assignedDelegate.Length <= 1 &&
                         (assignedOwner == "none" ? assignedDelegate.Length == 0 : Id(assignedOwner, out _)) &&
                         (assignedDelegate is [] || Id(assignedDelegate[0], out _) &&
                             !string.Equals(assignedDelegate[0], assignedOwner, StringComparison.OrdinalIgnoreCase)):
                    method = HttpMethod.Put;
                    path = root + $"/backlog/{assignedTask}/assignment?revision={Uri.EscapeDataString(backlogRevision)}" +
                        (assignedOwner == "none" ? "" : "&owner=" + assignedOwner) +
                        (assignedDelegate is [var delegateArg] ? "&delegatePrincipal=" + delegateArg : "");
                    break;
                case ["source", "status" or "sync" or "reconcile", var connectionArg, var container]
                    when Id(connectionArg, out var connection) && container is { Length: > 0 and <= 256 } &&
                        !container.Any(char.IsControl) && paging.Count == 0:
                    var sourcePath = root + $"/work-sources/{connection:D}";
                    var selection = "?container=" + Uri.EscapeDataString(container);
                    if (args[1] == "status") path = sourcePath + selection;
                    else
                    {
                        method = HttpMethod.Post;
                        path = sourcePath + "/sync" + selection + (args[1] == "reconcile" ? "&reconcile=true" : "");
                    }
                    break;
                case ["run", "history", var task] when Id(task, out _): path = root + $"/backlog/{task}/runs"; break;
                case ["run", "history", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run) + "/history"; break;
                case ["run", "graph", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run) + "/graph"; break;
                case ["run", "output", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run) + "/output"; break;
                case ["run", "show", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run); break;
                case ["run", "review-intent", var reviewedOperationArg] when Id(reviewedOperationArg, out var reviewedOperation):
                    path = root + $"/engineering/intents/{reviewedOperation:D}/candidate";
                    break;
                case ["run", "export-intent", var exportOperationArg] when Id(exportOperationArg, out var exportOperation):
                    if (!privateLoopback || !origin.IsLoopback) return Emit("local-export-required", 403, null, json);
                    path = root + $"/engineering/intents/{exportOperation:D}/candidate/export";
                    break;
                case ["run", "apply-intent", var applyOperationArg, var approvedDigest]
                    when Id(applyOperationArg, out var applyOperation) && approvedDigest is { Length: 64 } &&
                         approvedDigest.All(char.IsAsciiHexDigitUpper):
                {
                    if (machine || confirm is null) return Emit("interactive-approval-required", 403, null, json);
                    var answer = await confirm("Confirm this exact local delivery by typing the complete candidate digest:");
                    if (!string.Equals(answer, approvedDigest, StringComparison.Ordinal))
                        return Emit("approval-cancelled", 409, null, json);
                    method = HttpMethod.Post;
                    path = root + $"/engineering/intents/{applyOperation:D}/candidate/{approvedDigest}/apply";
                    break;
                }
                case ["run", "execute-intent", var executionOperationArg]
                    when Id(executionOperationArg, out var executionOperation):
                    method = HttpMethod.Post;
                    path = root + $"/engineering/intents/{executionOperation:D}/execute";
                    break;
                case ["run", "capture-source", var sourceOperationArg, var expectedRunArg]
                    when Id(sourceOperationArg, out var sourceOperation) && Id(expectedRunArg, out var expectedRun):
                    method = HttpMethod.Post;
                    path = root + $"/engineering/intents/{sourceOperation:D}/source";
                    expectedWorkspaceResponse = data => MatchesSourceBaseline(data, expectedRun);
                    break;
                case ["run", "intent", var intentProjectArg, var intentProfileArg, var profileVersionArg,
                    ("Analyze" or "Assist" or "Build") and var intentMode, var intentOperationArg, .. var intentInput]
                    when Id(intentProjectArg, out var intentProject) && Id(intentProfileArg, out var intentProfile) &&
                         ProjectRevision(profileVersionArg, out var profileVersion) && profileVersion > 0 &&
                         Id(intentOperationArg, out var intentOperation):
                {
                    Guid? importedTask = null;
                    string? taskRevision = null;
                    string? prompt = null;
                    Guid? supersedes = null;
                    if (intentMode == "Build" && intentInput is ["task", _, _, "--supersedes", var predecessor] &&
                        Id(predecessor, out var precedingRun))
                    {
                        supersedes = precedingRun;
                        intentInput = intentInput[..3];
                    }
                    if (intentInput is ["prompt", var promptPath])
                        prompt = await ReadIntentPromptAsync(promptPath, cancellationToken);
                    else if (intentInput is ["task", var importedArg, var expectedRevision] &&
                             Id(importedArg, out var imported) && expectedRevision.Length is > 0 and <= 256 &&
                             !expectedRevision.Any(char.IsControl))
                    {
                        importedTask = imported;
                        taskRevision = expectedRevision;
                    }
                    else return Emit("invalid-command", 400, null, json);
                    if (prompt is null && importedTask is null) return Emit("invalid-prompt", 400, null, json);

                    method = HttpMethod.Post;
                    path = root + "/engineering/intents";
                    body = EncodeCommandBody(writer =>
                    {
                        writer.WriteString("operation", intentOperation);
                        writer.WriteString("project", intentProject);
                        writer.WriteString("profile", intentProfile);
                        writer.WriteNumber("profileRevision", profileVersion);
                        writer.WriteString("mode", intentMode);
                        if (importedTask is { } taskId)
                        {
                            writer.WriteString("importedTask", taskId);
                            writer.WriteString("expectedTaskRevision", taskRevision);
                            if (supersedes is { } previous) writer.WriteString("supersedes", previous);
                        }
                        else writer.WriteString("prompt", prompt);
                    });
                    expectedWorkspaceResponse = data => MatchesIntent(data, intentProject, intentProfile, profileVersion,
                        intentMode, importedTask, taskRevision, supersedes);
                    break;
                }
                case ["run", "start", var task, var run, var mode] when Id(task, out _) && Id(run, out _) && mode is "Analyze" or "Assist" or "Build":
                    path = Run(root, task, run) + "?mode=" + mode; method = HttpMethod.Post; break;
                case ["assist" or "run", "continue", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run) + "/continue"; method = HttpMethod.Post; break;
                case ["run", "cancel", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run) + "/cancel"; method = HttpMethod.Post; break;
                case ["questions", "list"]: path = root + "/questions"; break;
                case ["questions", "answer", var run, var file] when Id(run, out _):
                    path = $"api/v1/runs/{run}/clarification/answer";
                    body = await ReadAnswer(file, cancellationToken); method = HttpMethod.Post; break;
                case ["report", "task", var task] when Id(task, out _):
                    path = root + $"/reports/tasks/{task}"; break;
                case ["report", "outcome", var task, var file] when Id(task, out _):
                {
                    if (machine || confirm is null) return Emit("interactive-outcome-confirmation-required", 403, null, json);
                    var metadata = await Send(HttpMethod.Get, root + $"/reports/tasks/{task}", null, cancellationToken);
                    if (commandGeneration != Volatile.Read(ref generation)) return Emit("session-changed", 409, null, json);
                    if (metadata.Code != 200) return Emit(metadata.Status, metadata.Code, metadata.Data, json);
                    Emit(metadata.Status, metadata.Code, metadata.Data, json);
                    body = await ReadOutcome(file, cancellationToken);
                    using var supplied = JsonDocument.Parse(body);
                    if (bearer is { } currentBearer && ContainsSecret(supplied.RootElement, currentBearer))
                        return Emit("invalid-outcome-input", 400, null, json);
                    Emit("outcome-review", 0, supplied.RootElement, json);
                    var disposition = supplied.RootElement.GetProperty("disposition").GetString()!;
                    var answer = await confirm($"Confirm the reviewed outcome for task {task}. Type {disposition}; this does not approve publication:");
                    if (!string.Equals(answer, disposition, StringComparison.Ordinal)) return Emit("approval-cancelled", 409, null, json);
                    path = root + $"/reports/tasks/{task}/outcomes"; method = HttpMethod.Post; break;
                }
                case ["report", "self-financial", var week] when Week(week):
                    path = root + $"/reports/self/financial?week={week}"; break;
                case ["report", "self", var week] when Week(week):
                    path = root + "/reports/self?week=" + week; break;
                case ["report", "aggregate", var week] when Week(week):
                    path = root + "/reports/aggregate?week=" + week; break;
                case ["report", "member", var member, var week] when Id(member, out _) && Week(week):
                    path = root + $"/reports/members/{member}?week=" + week; break;
                case ["balance"]: path = root + "/balance"; break;
                case ["usage", var from, var to] when Date(from) && Date(to):
                    path = root + "/activity/self?fromUtc=" + Uri.EscapeDataString(from) + "&toUtc=" + Uri.EscapeDataString(to); break;
                case ["candidate", "show", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run) + "/candidate/review"; break;
                case ["candidate", "manifest", var task, var run] when Id(task, out _) && Id(run, out _):
                    path = Run(root, task, run) + "/candidate/publication"; break;
                case ["candidate", "approve", var task, var run] when Id(task, out _) && Id(run, out _):
                {
                    if (machine || confirm is null) return Emit("interactive-approval-required", 403, null, json);
                    var review = await Send(HttpMethod.Get, Run(root, task, run) + "/candidate/review", null, cancellationToken);
                    if (commandGeneration != Volatile.Read(ref generation)) return Emit("session-changed", 409, null, json);
                    if (review.Code != 200) return Emit(review.Status, review.Code, review.Data, json);
                    Emit(review.Status, review.Code, review.Data, json);
                    var manifest = await Send(HttpMethod.Get, Run(root, task, run) + "/candidate/publication", null, cancellationToken, extended: true);
                    if (commandGeneration != Volatile.Read(ref generation)) return Emit("session-changed", 409, null, json);
                    if (manifest.Code != 200) return Emit(manifest.Status, manifest.Code, manifest.Data, json);
                    if (review.Data is not { } reviewedData || manifest.Data is not { } manifestData ||
                        !ReviewMatches(reviewedData, manifestData, workspace, Guid.Parse(task), Guid.Parse(run)))
                        return Emit("conflict", 409, null, json);
                    Emit(manifest.Status, manifest.Code, manifest.Data, json);
                    if (manifest.Data is not { } data || !data.TryGetProperty("digest", out var digestValue) ||
                        digestValue.GetString() is not { } digest || !Digest(digest)) return Emit("invalid-response", 502, null, json);
                    var answer = await confirm("Review the manifest above. To approve only this exact publication, type its full digest:");
                    if (!string.Equals(answer, digest, StringComparison.Ordinal)) return Emit("approval-cancelled", 409, null, json);
                    path = Run(root, task, run) + $"/candidate/publication/{digest}/approve"; method = HttpMethod.Post; break;
                }
                case ["candidate", "reconcile", var task, var run, var digest] when Id(task, out _) && Id(run, out _) && Digest(digest):
                    path = Run(root, task, run) + $"/candidate/publication/{digest}/reconcile"; method = HttpMethod.Post; break;
                case ["candidate", "publish", var task, var run, var digest] when Id(task, out _) && Id(run, out _) && Digest(digest):
                    path = Run(root, task, run) + $"/candidate/publication/{digest}/publish"; method = HttpMethod.Post; break;
                default: return Emit("invalid-command", 400, null, json);
            }
            if (paging.Count > 0) path += "?" + string.Join("&", paging);
            // Poll only read operations; never repeat a mutation after uncertainty.
            if (beforeGovernance != null) path += "?before=" + beforeGovernance;
            if (poll > 1 && method != HttpMethod.Get) return Emit("invalid-poll", 400, null, json);
            var privateBuild = privateLoopback && origin.IsLoopback && args is ["run", "execute-intent", _];
            var sourceCapture = args is ["run", "capture-source", _, _];
            // The manifest and its approval fetch the reviewed source to create and confirm the exact commit.
            var publicationCommand = args is ["candidate", "publish" or "reconcile", _, _, _] or ["candidate", "manifest" or "approve", _, _];
            // A continuation runs the next stage inline. The server completes a committed
            // dispatch regardless of this client, but waiting avoids a misleading timeout.
            var stageContinuation = args is ["assist" or "run", "continue", _, _];
            // Remote source acquisition can run for two minutes before sending response headers.
            var extended = privateBuild || sourceCapture || publicationCommand || stageContinuation;
            var guardedApply = privateLoopback && origin.IsLoopback && args is ["run", "apply-intent", _, _];
            var maximumResponse = privateLoopback && origin.IsLoopback && args is ["run", "export-intent", _]
                ? MaximumCandidateExportBytes : MaximumBytes;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(extended ? ExtendedOperationDeadline : TimeSpan.FromSeconds(60));
            Response response = new("unavailable", 503, null);
            for (var attempt = 0; attempt < poll; attempt++)
            {
                if (commandGeneration != Volatile.Read(ref generation)) return Emit("session-changed", 409, null, json);
                response = await Send(method, path, body, deadline.Token, extended, guardedApply, maximumResponse);
                if (response.Code != 401 && commandGeneration != Volatile.Read(ref generation)) return Emit("session-changed", 409, null, json);
                if (response.Status != "waiting" || attempt + 1 == poll) break;
                await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token);
            }
            if (teamWorkspaceOperation is { } creation && response.Code is 200 or 201 &&
                !MatchesTeamWorkspaceReceipt(response.Data, creation))
                return Emit("invalid-response", 502, null, json);
            if (expectedDelegation is not null && response.Code is 200 or 201 &&
                !WorkspaceDelegationCommand.MatchesReceipt(response.Data, expectedDelegation))
                return Emit("invalid-response", 502, null, json);
            if (expectedWorkspaceResponse is not null && response.Code is >= 200 and < 300 &&
                (args is ["project", ..] or ["run", "intent" or "capture-source", ..] || response.Code is 200 or 201) && !expectedWorkspaceResponse(response.Data))
                return Emit("invalid-response", 502, null, json);
            if (args is ["run", "cancel", _, _] && response.Code == 202 &&
                response.Data is { ValueKind: JsonValueKind.Object } cancelled &&
                cancelled.TryGetProperty("state", out var cancelState) && cancelState.ValueKind == JsonValueKind.String &&
                cancelState.ValueEquals("Cancelled") && cancelled.TryGetProperty("status", out var cancelDisposition) &&
                cancelDisposition.ValueKind == JsonValueKind.String && cancelDisposition.GetString() is "Applied" or "AlreadyApplied")
                return Emit("ok", response.Code, response.Data, json);
            if (privateBuild && response.Code == 202 && response.Data is { ValueKind: JsonValueKind.Object } build &&
                build.TryGetProperty("status", out var buildDisposition) && buildDisposition.ValueKind == JsonValueKind.String &&
                buildDisposition.GetString() is "Applied" or "AlreadyApplied" &&
                build.TryGetProperty("state", out var buildState) &&
                (buildState.ValueKind == JsonValueKind.Null || buildState.ValueEquals("Completed")))
                return Emit("ok", response.Code, response.Data, json);
            return Emit(response.Status, response.Code, response.Data, json);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or
            OperationCanceledException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Keep the machine contract stable and use fixed guidance for interactive sessions.
            var exit = Emit("unavailable-or-invalid-input", 503, null, json);
            if (!machine && !json)
            {
                var hint = exception switch
                {
                    HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
                        "Check the configured management endpoint and its approved TLS trust settings.",
                    HttpRequestException => "Check that the configured management service is reachable and ready.",
                    OperationCanceledException => "The operation did not return a confirmed result. Check its status before retrying.",
                    _ => "Check the command inputs and the management service status before retrying."
                };
                output.WriteLine(hint);
            }
            return exit;
        }
    }

    private static async Task<string?> ReadIntentPromptAsync(string path, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
        var length = file.Length;
        if (length is <= 0 or > 8192) return null;
        var bytes = new byte[(int)length];
        await file.ReadExactlyAsync(bytes, token);
        if (file.ReadByte() != -1) return null;
        try
        {
            var prompt = new System.Text.UTF8Encoding(false, true).GetString(bytes);
            return string.IsNullOrWhiteSpace(prompt) || prompt.Contains('\0') ? null : prompt;
        }
        catch (System.Text.DecoderFallbackException)
        {
            return null;
        }
    }

    private static bool MatchesSourceBaseline(JsonElement? payload, Guid run) =>
        payload is { ValueKind: JsonValueKind.Object } row && row.EnumerateObject().Count() == 4 &&
        row.TryGetProperty("run", out var runValue) && runValue.ValueKind == JsonValueKind.String &&
        runValue.TryGetGuid(out var actualRun) && actualRun == run &&
        row.TryGetProperty("repository", out var repository) && repository.ValueKind == JsonValueKind.String &&
        repository.TryGetGuid(out var repo) && repo != Guid.Empty &&
        row.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String &&
        digest.GetString() is { } text && Digest(text) &&
        row.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String &&
        state.ValueEquals("AwaitingExecutionAuthority");

    private static bool MatchesIntent(JsonElement? payload, Guid project, Guid profile, long revision, string mode,
        Guid? importedTask, string? expectedTaskRevision, Guid? supersedes) =>
        payload is { ValueKind: JsonValueKind.Object } row && row.EnumerateObject().Count() == (supersedes.HasValue ? 9 : 8) &&
        (!supersedes.HasValue || row.TryGetProperty("supersedes", out var predecessor) &&
            predecessor.ValueKind == JsonValueKind.String && predecessor.TryGetGuid(out var previous) && previous == supersedes) &&
        row.TryGetProperty("project", out var projectValue) && projectValue.ValueKind == JsonValueKind.String &&
        projectValue.TryGetGuid(out var projectId) && projectId == project &&
        row.TryGetProperty("profile", out var profileValue) && profileValue.ValueKind == JsonValueKind.String &&
        profileValue.TryGetGuid(out var profileId) && profileId == profile &&
        row.TryGetProperty("profileRevision", out var profileRevision) && profileRevision.ValueKind == JsonValueKind.Number &&
        profileRevision.TryGetInt64(out var version) && version == revision &&
        row.TryGetProperty("task", out var task) && task.ValueKind == JsonValueKind.String &&
        task.TryGetGuid(out var taskId) && taskId != Guid.Empty && (!importedTask.HasValue || taskId == importedTask) &&
        row.TryGetProperty("taskRevision", out var taskRevision) && taskRevision.ValueKind == JsonValueKind.String &&
        taskRevision.GetString() is { Length: > 0 and <= 256 } value &&
        (expectedTaskRevision is null ? Digest(value) : value == expectedTaskRevision) &&
        row.TryGetProperty("run", out var run) && run.ValueKind == JsonValueKind.String &&
        run.TryGetGuid(out var runId) && runId != Guid.Empty && runId != taskId &&
        row.TryGetProperty("mode", out var modeValue) && modeValue.ValueKind == JsonValueKind.String && modeValue.ValueEquals(mode) &&
        row.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String && state.ValueEquals("AwaitingSourceAndAuthority");

    private static byte[] EncodeCommandBody(Action<Utf8JsonWriter> encode)
    {
        using var payload = new MemoryStream();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            encode(writer);
            writer.WriteEndObject();
        }
        return payload.ToArray();
    }

    private static bool BacklogRevision(string value) =>
        value.Split(':') is [var version, var mapping] && ProjectRevision(version, out _) && ProjectRevision(mapping, out _);

    private static bool ProjectRevision(string value, out long revision) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out revision) && revision is >= 0 and < long.MaxValue;

    private static bool ValidProjectSettingsPage(JsonElement? payload, string collection, int limit)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } page || page.EnumerateObject().Count() != 2 ||
            !page.TryGetProperty(collection, out var rows) || rows.ValueKind != JsonValueKind.Array ||
            rows.GetArrayLength() > limit || !page.TryGetProperty("after", out var after)) return false;
        var identities = new HashSet<Guid>();
        var last = Guid.Empty;
        foreach (var row in rows.EnumerateArray())
        {
            if (!ValidProjectSetting(row, collection, allowSourceKind: collection == "profiles")) return false;
            last = row.GetProperty(collection == "members" ? "principal" : "id").GetGuid();
            if (!identities.Add(last)) return false;
        }
        return after.ValueKind == JsonValueKind.Null || rows.GetArrayLength() == limit &&
            after.ValueKind == JsonValueKind.String && after.TryGetGuid(out var cursor) && cursor == last;
    }

    private static bool ValidProjectSetting(JsonElement row, string collection, Guid? expectedId = null,
        long? expectedRevision = null, bool? expectedActive = null, string? expectedName = null, bool allowSourceKind = false)
    {
        var member = collection == "members";
        if (row.ValueKind != JsonValueKind.Object) return false;
        var fields = row.EnumerateObject().Count();
        if ((fields != 3 && !(fields == 4 && allowSourceKind &&
                 row.TryGetProperty("sourceKind", out var sourceKind) && sourceKind.ValueEquals("remote-git"))) ||
            !row.TryGetProperty(member ? "principal" : "id", out var identity) || identity.ValueKind != JsonValueKind.String ||
            !identity.TryGetGuid(out var id) || id == Guid.Empty || (expectedId.HasValue && id != expectedId) ||
            !row.TryGetProperty("revision", out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out var revision) || revision < 1 || (expectedRevision.HasValue && revision != expectedRevision)) return false;
        return member
            ? row.TryGetProperty("active", out var active) && active.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                (!expectedActive.HasValue || active.GetBoolean() == expectedActive)
            : row.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                name.GetString() is { } text && ValidProjectName(text) && (expectedName is null || text == expectedName);
    }

    private static bool ValidProjectPage(JsonElement? payload, Guid workspace) =>
        payload is { ValueKind: JsonValueKind.Object } page && page.EnumerateObject().Count() == 3 &&
        page.TryGetProperty("personalCreationAllowed", out var personal) && personal.ValueKind is JsonValueKind.True or JsonValueKind.False &&
        page.TryGetProperty("after", out var after) && (after.ValueKind == JsonValueKind.Null ||
            after.ValueKind == JsonValueKind.String && after.TryGetGuid(out var cursor) && cursor != Guid.Empty) &&
        page.TryGetProperty("projects", out var projects) && projects.ValueKind == JsonValueKind.Array &&
        projects.GetArrayLength() <= 100 && projects.EnumerateArray().All(project => ValidProject(project, workspace));

    private static bool ValidProject(JsonElement project, Guid workspace, string? expectedName = null, string? expectedVisibility = null) =>
        project.ValueKind == JsonValueKind.Object && project.EnumerateObject().Count() == 5 &&
        project.TryGetProperty("workspace", out var workspaceId) && workspaceId.ValueKind == JsonValueKind.String &&
        workspaceId.TryGetGuid(out var returnedWorkspace) && returnedWorkspace == workspace &&
        project.TryGetProperty("id", out var projectId) && projectId.ValueKind == JsonValueKind.String &&
        projectId.TryGetGuid(out var id) && id != Guid.Empty &&
        project.TryGetProperty("owner", out var ownerId) && ownerId.ValueKind == JsonValueKind.String &&
        ownerId.TryGetGuid(out var owner) && owner != Guid.Empty &&
        project.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
        name.GetString() is { } projectName && ValidProjectName(projectName) && (expectedName is null || projectName == expectedName) &&
        project.TryGetProperty("visibility", out var visibility) && visibility.ValueKind == JsonValueKind.String &&
        visibility.GetString() is "personal" or "shared" && (expectedVisibility is null || visibility.ValueEquals(expectedVisibility));

    private static bool ValidProjectName(string value) =>
        value.Length is > 0 and <= 120 && value == value.Trim() && !value.Any(char.IsControl);

    private static bool ExceptionHistoryCursor(string value) => value.Length is > 0 and <= 80 &&
        value.Split('.') is [var ticks, "0" or "1", var key, var ordinal] &&
        ticks.Length <= 19 && ticks.All(char.IsAsciiDigit) && Guid.TryParseExact(key, "N", out var request) &&
        request != Guid.Empty && ordinal.Length <= 19 && ordinal.All(char.IsAsciiDigit);

    private static bool ValidExceptionHistory(JsonElement? payload, Guid workspace, Guid grant) =>
        payload is { ValueKind: JsonValueKind.Object } page && page.EnumerateObject().Count() == 5 &&
        page.GetProperty("workspace").GetGuid() == workspace && page.GetProperty("grant").GetGuid() == grant &&
        page.GetProperty("source").GetString() == "retained-exception-decisions" &&
        (page.GetProperty("nextAfter") is { ValueKind: JsonValueKind.Null } ||
            page.GetProperty("nextAfter").GetString() is { } cursor && ExceptionHistoryCursor(cursor)) &&
        page.GetProperty("rows") is { ValueKind: JsonValueKind.Array } rows && rows.GetArrayLength() <= 25 &&
        rows.EnumerateArray().All(row => row.ValueKind == JsonValueKind.Object && row.EnumerateObject().Count() == 5 &&
            row.GetProperty("request").GetGuid() != Guid.Empty &&
            row.GetProperty("action").GetString() is "Preview" or "Activate" or "Use" or "Request" or "Restore" or "Reconcile" &&
            row.GetProperty("outcome").GetString() is "Allowed" or "Denied" or "Exceptional" or "Expired" or "Restored" or
                "Unconfirmed" or "Resolved" or "Reconciled" &&
            row.GetProperty("at").GetDateTimeOffset().Offset == TimeSpan.Zero &&
            row.GetProperty("expiresAt").GetDateTimeOffset().Offset == TimeSpan.Zero);

    private static bool MatchesTeamWorkspaceReceipt(JsonElement? payload, Guid operation) =>
        payload is { ValueKind: JsonValueKind.Object } receipt && receipt.EnumerateObject().Count() == 3 &&
        receipt.TryGetProperty("operation", out var operationId) && operationId.ValueKind == JsonValueKind.String &&
        operationId.TryGetGuid(out var returnedOperation) && returnedOperation == operation &&
        receipt.TryGetProperty("workspace", out var workspaceId) && workspaceId.ValueKind == JsonValueKind.String &&
        workspaceId.TryGetGuid(out var workspace) && workspace != Guid.Empty &&
        receipt.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.Number &&
        revision.TryGetInt64(out var version) && version == 1;

    private static bool ReviewMatches(JsonElement review, JsonElement publication, Guid workspace, Guid task, Guid run)
    {
        try
        {
            var evidence = review.GetProperty("evidence");
            var manifest = publication.GetProperty("manifest");
            var git = manifest.GetProperty("git");
            var report = review.GetProperty("reportDigest").GetString();
            var diff = evidence.GetProperty("diffDigest").GetString();
            var repositoryKey = git.GetProperty("repositoryKey").GetString();
            return report is not null && Digest(report) && diff is not null && Digest(diff) && repositoryKey is not null &&
                manifest.GetProperty("workspace").GetGuid() == workspace && manifest.GetProperty("task").GetGuid() == task &&
                manifest.GetProperty("run").GetGuid() == run && evidence.GetProperty("run").GetGuid() == run &&
                evidence.GetProperty("taskRevision").GetString() is { Length: > 0 } revision && revision == manifest.GetProperty("taskRevision").GetString() &&
                diff == manifest.GetProperty("diffDigest").GetString() && report == manifest.GetProperty("reportDigest").GetString() &&
                ExactReviewSource();

            bool ExactReviewSource()
            {
                var revisions = evidence.GetProperty("baseRevisions");
                if (!review.TryGetProperty("remoteSource", out var source))
                    return revisions.GetProperty(repositoryKey!).GetString() is { Length: > 0 } basis &&
                        basis == git.GetProperty("baseCommit").GetString();
                var entries = revisions.EnumerateObject().ToArray();
                return entries.Length == 1 && source.GetProperty("repository").TryGetGuid(out var repository) &&
                    repository != Guid.Empty && entries[0].Name == repository.ToString("D") &&
                    source.GetProperty("sourceDigest").GetString() is { } digest && Digest(digest) &&
                    entries[0].Value.GetString() == digest &&
                    source.GetProperty("repositoryKey").GetString() == repositoryKey &&
                    source.GetProperty("repositoryId").GetString() == git.GetProperty("repositoryId").GetString() &&
                    source.GetProperty("commit").GetString() == git.GetProperty("baseCommit").GetString() &&
                    source.GetProperty("candidateReference").GetString() == manifest.GetProperty("acceptedEvidence").GetString();
            }
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        { return false; }
    }

    private static async Task<byte[]> ReadOutcome(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length is <= 0 or > 4096) throw new ArgumentException("Outcome size.");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (bytes.Length > 4096) throw new ArgumentException("Outcome size.");
        using var json = JsonDocument.Parse(bytes);
        var value = json.RootElement;
        string[] fields = ["operation", "expectedRevision", "run", "candidateDigest", "reportDigest", "disposition", "supersedes"];
        if (value.ValueKind != JsonValueKind.Object || fields.Any(name => !value.TryGetProperty(name, out _)) ||
            value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != value.EnumerateObject().Count() ||
            value.EnumerateObject().Any(p => !fields.Contains(p.Name, StringComparer.Ordinal) && p.Name != "materialRework") ||
            !Id(value.GetProperty("operation").GetString() ?? "", out _) ||
            !Id(value.GetProperty("run").GetString() ?? "", out _) ||
            !value.GetProperty("expectedRevision").TryGetInt64(out var revision) || revision < 0 ||
            value.GetProperty("disposition").GetString() is not ("Accepted" or "Rejected" or "Cancelled"))
            throw new ArgumentException("Outcome fields.");
        if (value.TryGetProperty("materialRework", out var rework) && rework.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException("Outcome review fields.");
        foreach (var name in new[] { "candidateDigest", "reportDigest" })
            if (value.GetProperty(name) is { ValueKind: not JsonValueKind.Null } digest &&
                (digest.ValueKind != JsonValueKind.String || !Digest(digest.GetString()!)))
                throw new ArgumentException("Outcome digest.");
        if (value.GetProperty("supersedes") is { ValueKind: not JsonValueKind.Null } prior &&
            (prior.ValueKind != JsonValueKind.String || !Id(prior.GetString()!, out _)))
            throw new ArgumentException("Outcome correction.");
        return bytes;
    }

    private async Task<byte[]> ReadAnswer(string path, CancellationToken token)
    {
        var file = new FileInfo(path);
        if (file.Length is <= 0 or > 8192) throw new ArgumentException("Answer size.");
        var bytes = await File.ReadAllBytesAsync(path, token);
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (!root.TryGetProperty("scope", out var scope) || !scope.TryGetProperty("workspace", out var w) ||
            !Guid.TryParse(w.GetString(), out var actual) || actual != workspace ||
            !root.TryGetProperty("version", out var v) || !v.TryGetInt64(out _) ||
            !root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Answer scope.");
        return bytes;
    }

    private async Task<Response> Send(HttpMethod method, string path, byte[]? body, CancellationToken token,
        bool extended = false, bool guardedApply = false, int maximumResponse = MaximumBytes)
    {
        var requestGeneration = Volatile.Read(ref generation);
        var requestBearer = bearer;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(extended ? ExtendedOperationDeadline : TimeSpan.FromSeconds(15));
        using var headerDeadline = privateLoopback && !extended
            ? CancellationTokenSource.CreateLinkedTokenSource(deadline.Token) : null;
        headerDeadline?.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(method, new Uri(origin, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", requestBearer);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        if (body is not null)
        { request.Content = new ByteArrayContent(body); request.Content.Headers.ContentType = new("application/json"); }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerDeadline?.Token ?? deadline.Token);
        if (requestGeneration != Volatile.Read(ref generation)) throw new InvalidOperationException("Session changed.");
        var code = (int)response.StatusCode;
        if (code == 401) Logout();
        if (guardedApply && code == 503 &&
            response.Headers.TryGetValues("X-Confluxor-Delivery", out var reconciliation) &&
            reconciliation.SequenceEqual(["reconciliation-required"], StringComparer.Ordinal))
            return new("reconciliation-required", code, null);
        if (code == 422 && method == HttpMethod.Post &&
            path.EndsWith("/execute", StringComparison.Ordinal) && path.Contains("/engineering/intents/", StringComparison.Ordinal) &&
            response.Headers.TryGetValues("X-Confluxor-Engineering", out var engineering) &&
            engineering.SequenceEqual(["capacity-required"], StringComparer.Ordinal))
            return new("engineering-capacity-required", code, JsonSerializer.SerializeToElement(new
            {
                message = "Verify the workspace member allowance and the deployment's global and provider concurrency and token limits before resubmitting."
            }));
        if (code is 409 or 503 && method == HttpMethod.Post && path.Contains("/candidate/publication/", StringComparison.Ordinal) &&
            response.Headers.TryGetValues("X-Confluxor-Engineering", out var issueCheck) &&
            issueCheck.SequenceEqual([code == 409 ? "issue-changed" : "issue-unavailable"], StringComparer.Ordinal))
        {
            using var guidance = JsonDocument.Parse(code == 409
                ? """{"message":"The issue changed on GitHub after the review. Review the change, sync it, then request a new Build."}"""
                : """{"message":"The issue could not be checked on GitHub, so Confluxor stopped. Please try again."}""");
            return new(code == 409 ? "issue-changed" : "issue-unavailable", code, guidance.RootElement.Clone());
        }
        if (code == 409 && method == HttpMethod.Post && path.EndsWith("/engineering/intents", StringComparison.Ordinal) &&
            response.Headers.TryGetValues("X-Confluxor-Engineering", out var refusal) &&
            refusal.SequenceEqual(["issue-text-too-long"], StringComparer.Ordinal))
        {
            using var guidance = JsonDocument.Parse("""
                {"message":"This issue's text is over the 8,192-byte build limit. Shorten or split the issue, sync it, then request the build again."}
                """);
            return new("issue-text-too-long", code, guidance.RootElement.Clone());
        }
        if (code is < 200 or >= 300) return new(code switch
        { 401 => "sign-in-required", 403 => "denied", 404 => "not-found-or-denied", 409 => "conflict", _ => "unavailable" }, code, null);
        if (response.Content.Headers.ContentLength > maximumResponse) throw new IOException("Response size.");
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, deadline.Token)) > 0)
        { if (buffer.Length + read > maximumResponse) throw new IOException("Response size."); await buffer.WriteAsync(chunk.AsMemory(0, read), deadline.Token); }
        JsonElement? data = null;
        if (buffer.Length > 0)
        {
            var bytes = buffer.ToArray();
            // Even a faulty/malicious API response must not echo a bearer to the terminal.
            if (requestBearer is { } secret && Encoding.UTF8.GetString(bytes).Contains(secret, StringComparison.Ordinal))
                throw new IOException("Credential response.");
            using var document = JsonDocument.Parse(bytes);
            if (requestBearer is { } current && ContainsSecret(document.RootElement, current)) throw new IOException("Credential response.");
            data = document.RootElement.Clone();
        }
        if (requestGeneration != Volatile.Read(ref generation)) throw new InvalidOperationException("Session changed.");
        var waiting = code == 202 || data is { ValueKind: JsonValueKind.Object } value &&
            value.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String &&
            state.GetString() is "WaitingForInput" or "Queued" or "Deferred" or "Leased" or "Dispatching" or "ReconciliationRequired" or "AwaitingClarification";
        var status = waiting ? "waiting" : "ok";
        if (data is { ValueKind: JsonValueKind.Object } result)
        {
            if (result.TryGetProperty("stale", out var stale) && stale.ValueKind == JsonValueKind.True) status = "conflict";
            else if (result.TryGetProperty("state", out var terminal) && terminal.ValueKind == JsonValueKind.String &&
                terminal.GetString() is "Rejected" or "Cancelled" or "Failed") status = "failed";
        }
        return new(status, code, data);
    }

    private int Emit(string status, int httpStatus, JsonElement? data, bool json)
    {
        if (json)
        {
            using var memory = new MemoryStream();
            using (var writer = new Utf8JsonWriter(memory))
            {
                writer.WriteStartObject(); writer.WriteNumber("version", 1); writer.WriteString("status", status);
                writer.WriteNumber("httpStatus", httpStatus); writer.WritePropertyName("data");
                if (data is { } value) value.WriteTo(writer); else writer.WriteNullValue(); writer.WriteEndObject();
            }
            output.WriteLine(Encoding.UTF8.GetString(memory.ToArray()));
        }
        else
        {
            output.WriteLine($"STATUS\t{status}\nHTTP\t{httpStatus}");
            if (data is { } value) Render(value, "", output);
        }
        return status switch { "ok" or "signed-out" => 0, "waiting" => 3, "conflict" or "issue-changed" or "approval-cancelled" or "session-changed" or "reconciliation-required" => 4,
            "sign-in-required" or "denied" or "interactive-approval-required" or "interactive-outcome-confirmation-required" => 5, _ => 2 };
    }
    private static bool ContainsSecret(JsonElement value, string secret) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!.Contains(secret, StringComparison.Ordinal),
        JsonValueKind.Object => value.EnumerateObject().Any(p => p.Name.Contains(secret, StringComparison.Ordinal) || ContainsSecret(p.Value, secret)),
        JsonValueKind.Array => value.EnumerateArray().Any(item => ContainsSecret(item, secret)),
        _ => false
    };
    private static void Render(JsonElement value, string path, TextWriter writer)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject()) Render(property.Value, path.Length == 0 ? property.Name : path + "." + property.Name, writer);
        else if (value.ValueKind == JsonValueKind.Array)
        { var i = 0; foreach (var item in value.EnumerateArray()) Render(item, path + "[" + i++ + "]", writer); if (i == 0) writer.WriteLine(Safe(path) + "\t(empty)"); }
        else writer.WriteLine(Safe(path) + "\t" + Safe(value.ToString()));
    }
    private static string Safe(string value) => string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c));
    private static bool IsReceipt(string text) => text.Length==64 && text.All(char.IsAsciiHexDigitLower);
    private static bool Id(string text, out Guid id) => Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;
    private static bool Digest(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);
    private static bool Week(string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var date) && date.DayOfWeek == DayOfWeek.Monday;
    private static bool Day(string value, out DateOnly day) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    private static bool Date(string text) => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Offset == TimeSpan.Zero;
    private static string Run(string root, string task, string run) => root + $"/backlog/{task}/runs/{run}";
    private sealed record Response(string Status, int Code, JsonElement? Data);
}
