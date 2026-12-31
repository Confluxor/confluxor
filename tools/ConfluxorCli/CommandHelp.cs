using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Confluxor.Cli;

internal static class CommandHelp
{
    private const string Id1 = "11111111-1111-4111-8111-111111111111";
    private const string Id2 = "22222222-2222-4222-8222-222222222222";
    private const string Id3 = "33333333-3333-4333-8333-333333333333";
    private static readonly string Hash = new('a', 64);
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private const string NonnegativeInt64 = "0–9223372036854775807; ASCII decimal digits only";
    private const string PositiveInt64 = "1–9223372036854775807; ASCII decimal digits only";
    private const string LocalShellSyntax = "confluxor local [--profile NAME] [--owner bootstrap]";
    private const string LocalOneShotSyntax = LocalShellSyntax + " [--json] COMMAND ...";
    private const string ManagedLauncherSyntax = "confluxor [--loopback-ca PEM] --origin HTTPS_ORIGIN [--workspace UUID] --token-stdin [--json] COMMAND ...";
    private const string LoopbackCaGuidance = "--loopback-ca PEM supplies the deployment-approved CA for the private HTTPS loopback management endpoint, not the issuer CA. Place it before --origin in managed mode, or before login or local-login. Use an absolute path such as /absolute/path/to/management-ca.pem. The management origin must use 127.0.0.1, not localhost or IPv6.";
    private const string IssuerCaGuidance = "--issuer-ca PEM supplies the approved trust anchor for issuer discovery and sign-in, not for the management endpoint.";
    private const string ProviderReferenceFormat = "Qualified provider reference format: [A-Za-z0-9][A-Za-z0-9._:/-]{0,127}.";
    private const string UsdSpelling = " Use ASCII digits, with no sign or leading zeroes. Use 0 for a zero integer part (for example, 0.5). If you include a decimal point, put digits on both sides.";
    private sealed record Form(string Path, string Kind, string Paging, string Operands, string Description)
    {
        internal string[] Words => Path.Split(' ');
        internal string[] Parameters => Operands.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        internal bool Launcher => Kind == "L";
        internal bool ReadOnly => Kind == "R";
        internal bool SessionOnly => Kind == "T";
        internal bool Direct => Kind is "L" or "S" or "T";
    }

    // One row per syntax form. R=read, W=write, E=encoder-backed write,
    // I=interactive confirmation, X=execution, S=client session control,
    // T=prompt-only control, L=launcher. Paging: a=GUID cursor, v=event version, b=before, l=limit.
    private static readonly Form[] Forms = ParseForms();
    private const string Catalog = """
        login|L|-|REGISTRATION ISSUER_CA?|Open an interactive managed session using public client registration.
        issuer-check|L|-|REGISTRATION ISSUER_CA?|Verify issuer discovery without signing in. This contacts the configured issuer.
        local-login|L|-|LOOPBACK_ORIGIN OWNER_PURPOSE?|Open an interactive loopback session. Requires a trusted loopback CA supplied before local-login.
        bootstrap status|R|-||Check onboarding readiness and see what is still required.
        bootstrap personal-workspace|W|-|OPERATION OWNER DISPLAY_NAME|Create a personal workspace using the owner ID from onboarding. Requires bootstrap authority.
        workspace list|R|al||List workspaces available to the signed-in account.
        workspace|S|-|WORKSPACE|Validate membership and select a workspace for the current client session.
        workspace settings|R|-||Read workspace settings and current revisions.
        workspace providers|R|-||Read eligible providers and effective input limits.
        workspace provider-readiness|R|-||Read what is configured, verified or blocking for each installed provider.
        workspace delegated-providers|R|-||Read delegated provider eligibility.
        workspace provider-delegation|R|-|PRINCIPAL|Read one member's provider delegation and revision.
        workspace change-provider-delegation|E|-|OPERATION PRINCIPAL REVISION GRANT_SHA256 DISPOSITION EXPIRES_UTC*|Change a provider delegation. Requires workspace delegation authority.
        workspace routing-policy|R|-||Read the workspace routing policy and installation baseline.
        workspace restrict-routing|E|-|OPERATION REVISION INSTALLATION_SHA256 FALLBACKS PROVIDERS_CSV FUNDING_CSV MODEL_REF*|Narrow routing eligibility; cannot expand installation policy.
        workspace governance-delegation|R|-|PRINCIPAL RULE|Read a member's delegation for a governance rule.
        workspace set-governance-delegation|E|-|PRINCIPAL RULE OPERATION REVISION GRANT_SHA256 POLICY_VERSION POLICY_SHA256 DISPOSITION EXPIRES_UTC*|Change a governance delegation using current grant and policy evidence.
        workspace governance-evidence|R|-|RULE POLICY_VERSION|Read evidence for a specific governance policy version.
        workspace provider-input-limits|E|-|OPERATION REVISION INSTALLATION_SHA256 PROVIDERS_CSV LIMITS*|Set more restrictive workspace subscription input limits.
        workspace restrict-providers|E|-|OPERATION REVISION INSTALLATION_SHA256 PROVIDER*|Restrict providers using the current eligibility baseline.
        workspace allowance|E|-|ALLOCATION FUNDING LIMIT_USD OPENING_USD|Set a workspace allowance against an existing funding allocation. Does not create funding.
        workspace rename|E|-|OPERATION REVISION POLICY_SHA256 DISPLAY_NAME|Change the workspace display name using current settings evidence.
        project list|R|al||Find project IDs and whether personal project creation is allowed.
        project create|W|-|VISIBILITY NAME OPERATION|Create a personal or shared project where permitted.
        project members|R|al|PROJECT|List project members and membership revisions.
        project profiles|R|al|PROJECT|List project execution profiles and their revisions.
        project set-member|W|-|PROJECT PRINCIPAL MEMBER_ACTION PROJECT_REVISION OPERATION|Grant or revoke project membership.
        project save-profile|W|-|PROJECT PROFILE_OR_NEW PROJECT_REVISION NAME POLICY OPERATION|Save an execution profile under an authorized policy.
        task list|R|al||List tasks in the selected workspace.
        task show|R|-|TASK|Read task details, including its current revision.
        task assign|W|-|TASK BACKLOG_REVISION ASSIGNEE DELEGATE?|Confirm or clear a task's local assignment against its exact backlog revision. Requires workspace administrator authority.
        source status|R|-|CONNECTION CONTAINER|Check a configured work source and container.
        source sync|W|-|CONNECTION CONTAINER|Request synchronization of a configured work source.
        source reconcile|W|-|CONNECTION CONTAINER|Request reconciliation of a configured work source.
        run intent|W|-|PROJECT PROFILE PROFILE_REVISION MODE OPERATION prompt PROMPT_FILE|Submit a prompt as an engineering intent; submission does not authorize execution or publication.
        run intent|W|-|PROJECT PROFILE PROFILE_REVISION MODE OPERATION task TASK TASK_REVISION|Submit an imported task at its exact revision as an engineering intent.
        run intent|W|-|PROJECT PROFILE PROFILE_REVISION Build OPERATION task TASK TASK_REVISION --supersedes PREDECESSOR_RUN|Submit a replacement Build that supersedes an earlier run of the same task.
        run capture-source|W|-|INTENT_OPERATION EXPECTED_RUN|Capture the authorized source baseline for a submitted intent.
        run execute-intent|X|-|INTENT_OPERATION|Request execution after source capture and execution authority; may consume provider capacity or funds.
        run review-intent|R|-|INTENT_OPERATION|Read the candidate and review evidence for an intent.
        run export-intent|R|-|INTENT_OPERATION|Read a candidate export. Requires trusted private loopback; does not apply or publish it.
        run apply-intent|I|-|INTENT_OPERATION APPLY_DIGEST|Apply reviewed local delivery. Confirm the complete candidate digest in an authorized interactive session.
        run start|X|-|TASK NEW_RUN MODE|Start a run for an existing task; may consume provider capacity or funds.
        run continue|X|-|TASK RUN|Continue a waiting run; may consume provider capacity or funds.
        assist continue|X|-|TASK RUN|Continue a waiting run; equivalent to run continue.
        run cancel|W|-|TASK RUN|Request cancellation. Check the returned state before retrying.
        run show|R|-|TASK RUN|Read the current state of a run.
        run output|R|-|TASK RUN|Read the output of a run.
        run graph|R|-|TASK RUN|Read the execution graph.
        run history|R|al|TASK|List runs for a task.
        run history|R|vl|TASK RUN|Read events for one run; use a version cursor, not a GUID cursor.
        questions list|R|al||List requests waiting for clarification.
        questions answer|W|-|RUN ANSWER_FILE|Submit a scoped answer to a clarification request.
        candidate show|R|-|TASK RUN|Read candidate review evidence before deciding whether to approve.
        candidate manifest|R|-|TASK RUN|Read the exact publication manifest and digest.
        candidate approve|I|-|TASK RUN|Review both candidate and manifest, then type the full manifest digest. Approval is not publication.
        candidate publish|W|-|TASK RUN DIGEST|Request publication of the exact previously approved manifest. May write to an external destination.
        candidate reconcile|W|-|TASK RUN DIGEST|Reconcile an uncertain publication against its exact manifest digest.
        report self|R|-|WEEK|Read your weekly activity report.
        report self-financial|R|-|WEEK|Read your weekly financial report.
        report aggregate|R|-|WEEK|Read a workspace aggregate report. Requires reporting authority.
        report member|R|-|MEMBER WEEK|Read a member report. Requires reporting authority.
        report task|R|-|TASK|Read task outcome metadata and review evidence.
        report outcome|I|-|TASK OUTCOME_FILE|Record a reviewed task outcome after typing its disposition. Does not approve publication.
        balance|R|-||Read the selected workspace balance.
        usage|R|-|FROM_UTC TO_UTC|Read your activity over a UTC interval.
        observe execution|R|-|FROM_DAY UNTIL_DAY|Read execution metrics for a UTC date range.
        observe financial|R|-|FROM_DAY UNTIL_DAY|Read authorized financial metrics for a UTC date range.
        observe self-financial|R|-|FROM_DAY UNTIL_DAY|Read your financial metrics for a UTC date range.
        observe quality|R|-|FROM_DAY UNTIL_DAY|Read quality metrics for a UTC date range.
        observe providers|R|-|FROM_DAY UNTIL_DAY|Read provider metrics for a UTC date range.
        observe run|R|-|TASK RUN SEQUENCE?|Read run observations, optionally continuing after a sequence number.
        observe run-governance|R|al|TASK RUN|Read decisions for a run. Page size is 1–25.
        observe run-unresolved|R|-|TASK RUN|Read unresolved cases for a run.
        observe run-incidents|R|-|TASK RUN|Read incidents associated with a run.
        observe run-provider-evidence|R|-|TASK RUN|Read provider evidence associated with a run.
        observe exception-history|R|-|WORKSPACE GRANT HISTORY_CURSOR?|Read retained exception decisions for a workspace grant.
        observe incidents|R|-||List observed incidents.
        observe policies|R|-||List observability policies.
        observe incident|R|-|RULE|Read incident history for a rule.
        observe policy|R|-|RULE AFTER_POLICY_VERSION|Read policy versions after a version cursor.
        observe ack|W|-|RULE REVISION|Acknowledge an incident using its current revision.
        recovery list|R|al||List pending reconciliation cases.
        recovery resolve|W|-|JOB DISPATCH SOURCE_VERSION|Resolve a case using the exact terminal dispatch receipt version.
        platform capabilities|R|-||Read the current account's platform capabilities.
        platform configuration|R|-||Read installation configuration and effective controls.
        platform lifecycle|R|-||Read configuration lifecycle versions and status.
        platform maintenance status|R|-||Read the maintenance state, current epoch and any active leases.
        platform maintenance begin|W|-|OPERATION MAINTENANCE_EPOCH|Begin maintenance at the observed epoch. Refused while leases are active.
        platform maintenance end|W|-|OPERATION MAINTENANCE_EPOCH|End maintenance at the active maintenance epoch.
        platform observability|R|-||Read installation observability status.
        platform infrastructure|R|-||Read infrastructure status.
        platform runtime|R|-||Read runtime readiness and capacity.
        platform queue|R|-||Read queue status.
        platform trust|R|-||Read installation trust status.
        platform incidents|R|-||Read platform incidents.
        platform providers|R|-||Inspect available providers before configuring provider access.
        platform finance|R|al||Inspect funding accounts, ceilings and versions before any funding change.
        platform finance personal-capacity|R|-||Read personal subscription output capacity and retained exposure.
        platform governance|R|b||Read platform governance, optionally before a retained decision cursor.
        platform governance-rules|R|-||Read installation governance rules.
        platform governance-decisions|R|b||Read retained governance decisions.
        platform governance-exceptions|R|-||Read governance exceptions.
        platform telemetry-deliveries|R|-||Read telemetry delivery status.
        platform quality|R|-||Read quality evaluation status.
        platform drift|R|-||Read drift evaluation status.
        platform plan|E|-|BASE_REVISION ADMISSION DISPATCH_SWITCH PUBLICATION DISABLED_PROVIDER*|Preview stop-policy controls against the current configuration digest.
        platform stage|E|-|OPERATION VERSION BASE_REVISION ADMISSION DISPATCH_SWITCH PUBLICATION DISABLED_PROVIDER*|Stage a stop-policy change after review.
        platform activate|E|-|OPERATION VERSION BASE_REVISION LIFECYCLE_SOURCE|Activate a staged stop policy.
        platform rollback|E|-|OPERATION VERSION BASE_REVISION LIFECYCLE_SOURCE|Request rollback to an authorized stop-policy version.
        platform qualification start|X|-|OPERATION|Start personal qualification with authorized capacity and funding.
        platform qualification status|R|-|QUALIFICATION_OPERATION|Read personal qualification status for the operation in the selected workspace.
        platform credentials|R|-||List credential references, not secret values.
        platform credential|R|-|REFERENCE_SHA256|Read a credential reference record, not a secret value.
        platform validate-credential|W|-|OPERATION REFERENCE_SHA256 CREDENTIAL_VERSION RECEIPT_SHA256|Validate credential selection against the expected receipt.
        platform verify-credential-custody|W|-|OPERATION REFERENCE_SHA256 CREDENTIAL_VERSION RECEIPT_SHA256|Request credential custody verification against the expected receipt.
        platform create-workspace|W|-|OPERATION GRANT_SHA256 DISPLAY_NAME|Create a team workspace under the current grant.
        platform recovery-receipt|R|-|WORKSPACE JOB RECEIPT SOURCE_VERSION|Read a retained terminal recovery receipt.
        platform billing-reconcile|W|-|WORKSPACE JOB RECEIPT SOURCE_VERSION|Request reconciliation of a billing case using a terminal receipt.
        platform ceiling|E|-|OPERATION ACCOUNT ACCOUNT_VERSION CEILING|Change a funding account ceiling. Requires funding authority; does not grant provider access.
        platform models|X|-|MODEL_PROVIDER|Request provider model discovery using configured provider authority.
        platform models-receipt|X|-|MODEL_PROVIDER|Request a provider model discovery receipt.
        platform model-qualification|R|-|PROVIDER|Read qualification evidence for a provider.
        platform allocation metered|R|-||Read the metered monetary allocation ledger.
        platform allocation prepaid|R|-||Read the prepaid monetary credit allocation ledger.
        platform allocation {metered,prepaid} create|E|-|OPERATION ACCOUNT_VERSION TO_ACCOUNT AMOUNT|Create a funding allocation. Requires financial authority.
        platform allocation {metered,prepaid} transfer|E|-|OPERATION ACCOUNT_VERSION FROM_ACCOUNT TO_ACCOUNT AMOUNT|Transfer an allocation between distinct accounts. Requires financial authority.
        platform allocation {metered,prepaid} reverse|E|-|OPERATION ACCOUNT_VERSION SOURCE_VERSION|Reverse an allocation by exact ledger version. Requires financial authority.
        platform {routing,execution}|R|-||Read the engineering policy baseline and current generation.
        platform {routing,execution} declare|E|-|OPERATION VERSION INVENTORY BASE TARGET|Declare a policy change from the current baseline to an approved target.
        platform {routing,execution} activate|E|-|OPERATION VERSION INVENTORY BASE TARGET DECLARATION SOURCE_VERSION|Activate a declared change using its exact receipt and source version.
        platform provider-registration|R|-||Read provider registrations and current inventory.
        platform provider-registration declare|E|-|OPERATION VERSION INVENTORY BASE PROVIDER REGISTRATION_ACTION TARGET|Declare a provider registration transition.
        platform provider-registration activate|E|-|OPERATION VERSION INVENTORY BASE PROVIDER REGISTRATION_ACTION TARGET DECLARATION SOURCE_VERSION|Activate a declared provider transition using its exact receipt.
        platform provider-config|R|-||Read provider configuration and inventory; use approved generations for changes.
        platform provider-config input-limits|R|-||Read installation subscription input limits and their revision.
        platform provider-config input-limits set|E|-|OPERATION REVISION PROVIDER WORDS BYTES|Set installation subscription input limits for an eligible provider.
        platform provider-config plan|E|-|VERSION INVENTORY GENERATION|Request a plan and its digest for an approved provider configuration generation.
        platform provider-config stage|E|-|OPERATION VERSION INVENTORY GENERATION PLAN_SHA256|Stage the reviewed configuration plan.
        platform provider-config {activate,rollback}|E|-|OPERATION VERSION INVENTORY LIFECYCLE_SOURCE|Activate or roll back an authorized provider configuration version.
        platform telemetry-profile|R|-||Read active telemetry configuration and inventory.
        platform telemetry-profile stage|E|-|OPERATION VERSION INVENTORY GENERATION|Stage an approved telemetry generation.
        platform telemetry-profile {activate,rollback}|E|-|OPERATION VERSION INVENTORY LIFECYCLE_SOURCE|Activate or roll back an authorized telemetry version.
        platform engineering generations|R|-||Read approved engineering generations and inventory.
        platform engineering stage|E|-|OPERATION VERSION INVENTORY GENERATION|Stage an approved engineering generation.
        platform engineering {activate,rollback}|E|-|OPERATION VERSION INVENTORY LIFECYCLE_SOURCE|Activate or roll back an authorized engineering generation.
        logout|S|-||Clear the current client session and report signed-out. At the prompt, this also ends the session.
        exit|T|-||Close the interactive session and clear its in-memory sign-in without printing a signed-out result. Unlike logout, exit is only a prompt command.
        """;

    private static Form[] ParseForms() => Catalog.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .SelectMany(line =>
        {
            var fields = line.Split('|');
            var path = fields[0];
            var first = path.IndexOf('{');
            var last = path.IndexOf('}');
            var paths = first < 0 ? new[] { path } : path[(first + 1)..last].Split(',')
                .Select(word => path[..first] + word + path[(last + 1)..]).ToArray();
            return paths.Select(p => new Form(p, fields[1], fields[2], fields[3], fields[4]));
        }).OrderByDescending(form => form.Words.Length).ToArray();

    private static readonly Dictionary<string, (string Example, string Meaning)> Operands = new(StringComparer.Ordinal)
    {
        ["OPERATION"] = (Id1, "Operation UUID; generate a fresh one for a new action and retain it with the receipt."),
        ["INTENT_OPERATION"] = (Id1, "Reuse the operation UUID from the original run intent receipt. Do not generate a new UUID."),
        ["QUALIFICATION_OPERATION"] = (Id1, "Reuse the operation UUID supplied to platform qualification start. Do not generate a new UUID for this lookup."),
        ["OWNER"] = (Id2, "Owner UUID from the authorized onboarding record."),
        ["WORKSPACE"] = (Id2, "Workspace UUID from workspace list."),
        ["PROJECT"] = (Id2, "Project UUID from project list."),
        ["PROFILE"] = (Id3, "Execution profile UUID from project profiles (not a local installation profile)."),
        ["PROFILE_OR_NEW"] = ("new", "Use new at revision 0, otherwise use the profile UUID from project profiles."),
        ["PROFILE_REVISION"] = ("1", "Execution profile revision from project profiles (1–9223372036854775806; ASCII decimal digits only)."),
        ["PROJECT_REVISION"] = ("0", "Member or profile revision from its list (0–9223372036854775806; ASCII decimal digits only). Use 0 for a new record."),
        ["PRINCIPAL"] = (Id2, "Member principal UUID from the authorized member record."),
        ["MEMBER"] = (Id2, "Member principal UUID from the authorized member record."),
        ["TASK"] = (Id2, "Task UUID from task list or the intent receipt."),
        ["TASK_REVISION"] = ("revision-1", "Exact imported task revision from task show; 1–256 characters, no controls."),
        ["BACKLOG_REVISION"] = ("1:1", "Exact backlog revision from task show, VERSION:MAPPING; ASCII decimal digits on both sides."),
        ["ASSIGNEE"] = (Id3, "Owner principal UUID, or none to clear the assignment."),
        ["DELEGATE"] = (Id1, "Optional delegate principal UUID; must differ from the owner and is not accepted with none."),
        ["PREDECESSOR_RUN"] = (Id1, "Run UUID of the earlier Build that this one supersedes."),
        ["MAINTENANCE_EPOCH"] = ("1", "Epoch from platform maintenance status (" + NonnegativeInt64 + ")."),
        ["RUN"] = (Id3, "Run UUID from run history or the intent receipt."),
        ["NEW_RUN"] = (Id3, "Caller-chosen UUID for the new run. Generate a fresh run UUID for a new run and keep it to check status later."),
        ["EXPECTED_RUN"] = (Id3, "Expected run UUID from the intent receipt."),
        ["RULE"] = (Id3, "Governance or incident rule UUID from the relevant rule or incident list."),
        ["POLICY"] = (Id3, "Authorized execution policy UUID."),
        ["GRANT"] = (Id3, "Exception grant UUID from the governance decision record."),
        ["JOB"] = (Id2, "Job UUID from the reconciliation case."),
        ["DISPATCH"] = (Id3, "Dispatch receipt UUID from the reconciliation case."),
        ["RECEIPT"] = (Id3, "Terminal receipt UUID from the recovery or billing case."),
        ["ACCOUNT"] = (Id2, "Funding account UUID from platform finance."),
        ["ALLOCATION"] = (Id2, "Allocation UUID from the applicable metered or prepaid ledger."),
        ["FROM_ACCOUNT"] = (Id2, "Source account UUID from the allocation ledger."),
        ["TO_ACCOUNT"] = (Id3, "Destination account UUID from the allocation ledger."),
        ["BASE"] = (Id2, "Current baseline generation UUID from the corresponding read command."),
        ["TARGET"] = (Id3, "Approved target generation UUID; must differ from BASE."),
        ["GENERATION"] = (Id3, "Approved generation UUID from the corresponding configuration inventory."),
        ["DECLARATION"] = (Id2, "Declaration operation UUID from its receipt; must differ from OPERATION."),
        ["CREDENTIAL_VERSION"] = (Id3, "Exact credential version UUID from the credential reference record."),
        ["CONNECTION"] = (Id2, "Configured work-source connection UUID."),
        ["CONTAINER"] = ("backlog", "Configured source container name; 1–256 characters, no controls."),
        ["DISPLAY_NAME"] = ("Example", "Display name, 1–128 characters. On a launcher command line, use shell quoting for names containing spaces."),
        ["NAME"] = ("Example", "Name, 1–120 characters; no controls or leading/trailing whitespace. On a launcher command line, use shell quoting for names containing spaces."),
        ["VISIBILITY"] = ("personal", "personal or shared."),
        ["MEMBER_ACTION"] = ("grant", "grant or revoke."),
        ["MODE"] = ("Analyze", "Analyze, Assist or Build. Mode does not override execution or publication authority."),
        ["DISPOSITION"] = ("withdrawn", "active or withdrawn. An expiry is accepted only for active."),
        ["EXPIRES_UTC"] = ("2027-01-01T00:00:00Z", "UTC expiry: yyyy-MM-ddTHH:mm:ss[.ffffff]Z; only for active."),
        ["REVISION"] = ("0", "Revision from the corresponding settings or evidence read (" + NonnegativeInt64 + ")."),
        ["VERSION"] = ("0", "Current lifecycle or inventory version from the corresponding read (" + NonnegativeInt64 + ")."),
        ["ACCOUNT_VERSION"] = ("0", "Current ledger or account version (0–9223372036854775806; ASCII decimal digits only)."),
        ["SOURCE_VERSION"] = ("1", "Exact receipt or ledger version from the source operation (" + PositiveInt64 + ")."),
        ["LIFECYCLE_SOURCE"] = ("1", "Source version from the corresponding lifecycle record (" + NonnegativeInt64 + ")."),
        ["POLICY_VERSION"] = ("1", "Version from governance policy evidence (1–1024; ASCII decimal digits only)."),
        ["AFTER_POLICY_VERSION"] = ("0", "Policy version cursor (0–1024; ASCII decimal digits only)."),
        ["SEQUENCE"] = ("0", "Event sequence cursor from a previous page (" + NonnegativeInt64 + ")."),
        ["HISTORY_CURSOR"] = ("0.0.11111111111141118111111111111111.1", "Use nextAfter verbatim from the previous exception-history page. The cursor is 1–80 characters total, in four dot-separated parts: TICKS.KIND.REQUEST_UUID.ORDINAL. TICKS and ORDINAL each contain at most 19 ASCII decimal digits. KIND is 0 or 1. REQUEST_UUID is a nonzero UUID written as 32 hexadecimal digits without hyphens."),
        ["FROM_DAY"] = ("2026-12-14", "Inclusive start date in UTC, yyyy-MM-dd."),
        ["UNTIL_DAY"] = ("2026-12-15", "Exclusive end date in UTC, yyyy-MM-dd; 1–31 days after FROM_DAY. The end date itself is not included."),
        ["WEEK"] = ("2026-12-14", "Monday starting the UTC week, yyyy-MM-dd."),
        ["FROM_UTC"] = ("2026-12-14T00:00:00Z", "Start timestamp with zero UTC offset; use ISO 8601 with Z."),
        ["TO_UTC"] = ("2026-12-15T00:00:00Z", "End timestamp with zero UTC offset; use ISO 8601 with Z."),
        ["DIGEST"] = (Hash, "Exact manifest digest from candidate manifest: 64 hex digits."),
        ["APPLY_DIGEST"] = (Hash.ToUpperInvariant(), "Exact candidate digest from run review-intent: 64 uppercase hex digits."),
        ["GRANT_SHA256"] = (Hash, "Current grant revision digest from the authorized grant record; 64 lowercase hex digits."),
        ["INSTALLATION_SHA256"] = (Hash, "Installation baseline digest from the policy or eligibility read; 64 lowercase hex digits."),
        ["POLICY_SHA256"] = (Hash, "Current settings or governance policy digest from evidence; 64 lowercase hex digits."),
        ["INVENTORY"] = (Hash, "Current inventory digest from the matching platform read; 64 lowercase hex digits."),
        ["BASE_REVISION"] = (Hash, "Current stop-policy baseline digest from platform configuration; 64 lowercase hex digits."),
        ["PLAN_SHA256"] = (Hash, "Exact digest returned by provider-config plan; 64 lowercase hex digits."),
        ["REFERENCE_SHA256"] = (Hash, "Credential identifier from platform credentials; 64 lowercase hex digits, never a secret."),
        ["RECEIPT_SHA256"] = (Hash, "Expected credential receipt digest from the reference record; 64 lowercase hex digits."),
        ["MODEL_REF"] = (Hash, "0–64 distinct model reference digests, 64 lowercase hex digits each, one per argument."),
        ["PROVIDER"] = ("example-provider", "Use a provider from provider eligibility or inventory. " + ProviderReferenceFormat),
        ["MODEL_PROVIDER"] = ("example-provider", "Provider alias, 1–80 characters; starts alphanumeric, then ASCII alphanumerics or . _ -."),
        ["DISABLED_PROVIDER"] = ("example-provider", "Supply up to 128 distinct entries, one per argument. Comma-joined length at most 4096. Use a qualified provider reference or a simple ID of 1–128 ASCII letters, digits, hyphens, underscores or dots. " + ProviderReferenceFormat),
        ["PROVIDERS_CSV"] = ("-", "Comma-separated distinct provider references (max 64); use - for none. " + ProviderReferenceFormat),
        ["FUNDING_CSV"] = ("Local", "Comma-separated, distinct: Local, Subscription, MeteredMonetary, PrepaidMonetaryCredit; - for none."),
        ["FUNDING"] = ("MeteredMonetary", "MeteredMonetary or PrepaidMonetaryCredit."),
        ["FALLBACKS"] = ("0", "Maximum fallback count: 0 or 1."),
        ["REGISTRATION_ACTION"] = ("register", "register, disable or re-enable."),
        ["ADMISSION"] = ("disabled", "Admission switch: enabled or disabled."),
        ["DISPATCH_SWITCH"] = ("disabled", "Dispatch switch: enabled or disabled."),
        ["PUBLICATION"] = ("disabled", "Publication switch: enabled or disabled."),
        ["CEILING"] = ("10.25", "Exact nonnegative USD decimal, at most 10^24 and six fractional digits." + UsdSpelling),
        ["AMOUNT"] = ("10.25", "Exact positive USD decimal, at most 10^24 and six fractional digits." + UsdSpelling),
        ["LIMIT_USD"] = ("10.25", "Exact nonnegative USD allowance, at most 10^12 and six fractional digits." + UsdSpelling),
        ["OPENING_USD"] = ("0", "Exact nonnegative USD already consumed, no more than LIMIT_USD, with at most six fractional digits." + UsdSpelling),
        ["WORDS"] = ("512", "Subscription input word limit, 1–" + SubscriptionInputLimitCommand.MaximumStored + "."),
        ["BYTES"] = ("4096", "Subscription input byte limit, 1–" + SubscriptionInputLimitCommand.MaximumStored + "."),
        ["LIMITS"] = ("example-provider 512 4096", "Supply 0–64 PROVIDER WORDS BYTES triples. Each provider may appear at most once. Each word and byte limit is 1–" + SubscriptionInputLimitCommand.Maximum + "."),
        ["PROMPT_FILE"] = ("prompt.txt", "Path to a nonblank UTF-8 file without NUL, 1–8192 bytes."),
        ["ANSWER_FILE"] = ("answer.json", "JSON file, 1–8192 bytes. The CLI checks scope.workspace (a UUID string matching the selected workspace), version (a signed 64-bit JSON integer), and values (a JSON object). The API also requires scope.task (the task UUID) and scope.revision (the exact task revision for the clarification). In values, supply explicit answers for every required fact key in the clarification. The server checks the full scope, version and completeness."),
        ["OUTCOME_FILE"] = ("outcome.json", "Reviewed JSON object, 1–4096 bytes. Required operation and run are nonzero 8-4-4-4-12 UUID strings; expectedRevision is a nonnegative signed 64-bit JSON integer. Required candidateDigest and reportDigest each take exactly 64 hexadecimal digits (either case) as a string, or null. Required disposition is Accepted, Rejected or Cancelled. Required supersedes is a nonzero 8-4-4-4-12 UUID string or null. Optional materialRework is a JSON boolean, not null. No duplicate or unknown keys."),
        ["REGISTRATION"] = ("public-registration.json", "Public registration JSON provided by the deployment administrator, 1–16384 bytes. Supply one JSON object with exactly these case-sensitive string fields, each present once: origin, issuer, discovery, authorizationEndpoint, tokenEndpoint, clientId, redirectUri, resourceParameter, resource, and scope. Do not put access tokens or client secrets in this file."),
        ["ISSUER_CA"] = ("--issuer-ca issuer-ca.pem", "Optional PEM file supplied after REGISTRATION."),
        ["LOOPBACK_ORIGIN"] = ("https://127.0.0.1:8443", "HTTPS origin on 127.0.0.1, with no application path."),
        ["OWNER_PURPOSE"] = ("--owner bootstrap", "Optional --owner bootstrap or --owner exception; requires the corresponding owner authority."),
    };

    internal static bool Marker(string word) => word is "help" or "--help" or "-h";
    private static bool Starts(string[] words, string[] prefix) => words.AsSpan().StartsWith(prefix);
    private static string[] Append(string[] prefix, string[] tail) => [.. prefix, .. tail];
    private static bool InMode(Form form, bool? launcher) => launcher is null || form.Launcher == launcher.Value;
    private static bool IsTopic(string[] words, bool? launcher) =>
        words.Length == 0 || Forms.Any(form => InMode(form, launcher) && Starts(form.Words, words));
    private static string[] Nearest(string[] words, bool? launcher)
    {
        var length = 0;
        foreach (var form in Forms)
        {
            if (!InMode(form, launcher)) continue;
            var path = form.Words;
            var common = 0;
            while (common < words.Length && common < path.Length && words[common] == path[common])
                common++;
            length = Math.Max(length, common);
        }
        return length == words.Length ? words : words[..length];
    }

    // Bind opaque operands by syntax alone: a bad UUID or revision elsewhere
    // must not turn a path, name, or other literal into a request for help.
    private static HashSet<int> LiteralMarkers(string[] args, bool? launcher, HashSet<int> positionalMarkers)
    {
        var literals = new HashSet<int>();
        var command = args;
        if (launcher != true)
        {
            // A lone marker after the ledger requests topic help. If more
            // tokens follow, it occupies the action slot even if suffix parsing
            // will strip every token after it.
            if (args is ["platform", "allocation", "metered" or "prepaid", var action, _, ..] && Marker(action))
                literals.Add(3);

            // Inspect opaque slots before stripping anything: a container or
            // file named --limit is not offering a value slot to a help marker.
            var opaqueOptions = new HashSet<int>();
            foreach (var form in Forms)
            {
                var words = form.Words;
                if (form.Launcher || !Starts(args, words)) continue;
                var offsets = new HashSet<int>();
                Match(form.Parameters, args[words.Length..], out _, opaqueOptions: offsets);
                foreach (var offset in offsets) opaqueOptions.Add(words.Length + offset);
            }

            // Value occupancy is lexical, even in malformed placements that
            // the client will not strip. This does not alter CheckSyntax's
            // suffix order, accepted shapes, or errors for ordinary commands.
            for (var index = 0; index + 1 < args.Length; index++)
            {
                if (opaqueOptions.Contains(index) || !Marker(args[index + 1])) continue;
                if (args[index] == "--poll" || AllowsPagingSuffix(args) && IsPagingOption(args[index]))
                    literals.Add(index + 1);
            }

            if (TryReadPoll(command, out _)) command = command[..^2];
            while (HasPagingSuffix(command) && !opaqueOptions.Contains(command.Length - 2))
                command = command[..^2];
        }
        bool RevealsChild(string[] positional, int index) => index + 1 < positional.Length && Forms.Any(child =>
        {
            if (!InMode(child, launcher)) return false;
            var words = child.Words;
            return words.Length > index && words[index] == positional[index + 1] &&
                positional.AsSpan(0, index).SequenceEqual(words.AsSpan(0, index));
        });

        foreach (var form in Forms)
        {
            if (!InMode(form, launcher)) continue;
            var words = form.Words;
            var positional = form.Launcher ? args : command;
            if (!Starts(positional, words)) continue;
            var offsets = new HashSet<int>();
            var positionalOffsets = new HashSet<int>();
            // Match records operands as it consumes them. Preserve those bindings
            // even when something later makes the whole invocation invalid.
            Match(form.Parameters, positional[words.Length..], out _, offsets, positionalOffsets);
            foreach (var offset in offsets) literals.Add(words.Length + offset);
            foreach (var offset in positionalOffsets)
            {
                var index = words.Length + offset;
                positionalMarkers.Add(index);
                // Occupancy does not depend on arity or validation. A marker
                // before a stripped suffix is still in an operand slot: deleting
                // RUN in run history TASK RUN --limit 1 must not select task history.
                // Preserve inline lookup only at a real child-command boundary.
                if (index < args.Length - 1 && !RevealsChild(positional, index)) literals.Add(index);
            }
        }
        return literals;
    }

    // For explicit help, validate the entire target, not just its longest known prefix.
    internal static int? Handle(string[] args, bool leadingHelp, string[] context, bool? launcher = false,
        Func<string[], bool, string?>? prerequisite = null)
    {
        if (!leadingHelp && !args.Any(Marker)) return null;
        bool Complete(string[] words) => CheckSyntax(words, launcher == true, forHelp: true) is null;
        int Render(string[] target, bool complete)
        {
            var topic = Append(context, complete ? Topic(target, launcher) : target);
            if (prerequisite?.Invoke(target, complete) is { } message)
            {
                Console.Error.WriteLine(message);
                Show(topic, Console.Error);
                return 2;
            }
            return Show(topic, Console.Out);
        }

        if (leadingHelp)
        {
            var valid = Complete(args);
            return valid || IsTopic(args, launcher) ? Render(args, valid) : BadHelp(args, context, launcher);
        }
        var positionalMarkers = new HashSet<int>();
        var literals = LiteralMarkers(args, launcher, positionalMarkers);
        var markers = Enumerable.Range(0, args.Length)
            .Where(index => Marker(args[index]) && !literals.Contains(index)).ToArray();
        if (markers.Length == 0 || Complete(args) || Check(args, launcher == true) is null) return null;
        string[]? invalidTarget = null;
        var originalTopicLength = Topic(args, launcher).Length;
        var diagnosticDepth = -1;
        foreach (var index in markers)
        {
            string[] target = [.. args[..index], .. args[(index + 1)..]];
            var complete = Complete(target);
            if (complete || IsTopic(target, launcher)) return Render(target, complete);
            var depth = Topic(target, launcher).Length;
            // Removing a marker from a positional slot (even an optional
            // cursor or expiry) must not replace the ordinary parser error if
            // the rest is still invalid. Preserve diagnostics for a deeper
            // subcommand revealed by removing an inline group marker.
            if ((!positionalMarkers.Contains(index) || depth > originalTopicLength) && depth > diagnosticDepth)
            {
                invalidTarget = target;
                diagnosticDepth = depth;
            }
        }
        return invalidTarget is null ? null : BadHelp(invalidTarget, context, launcher);
    }

    // Recovery only: skip misplaced launcher flags to locate the command for
    // diagnostics. Never use the recovered tail for dispatch or to enable JSON.
    // A value-taking flag owns the next token even if that token looks like help.
    internal static string[] AfterMisplacedLauncherOptions(string[] args, bool local)
    {
        var index = 0;
        while (index < args.Length)
        {
            var flag = args[index];
            if (flag == "--json" || !local && flag == "--token-stdin") index++;
            else if (local ? flag is "--profile" or "--owner" : flag is "--origin" or "--workspace" or "--loopback-ca")
                index += Math.Min(2, args.Length - index);
            else break;
        }
        return index == 0 ? args : args[index..];
    }

    internal static int? MalformedLauncherHelp(string[] args, bool leadingHelp, string[] context, string guidance,
        bool? launcher = false)
    {
        if (!leadingHelp)
            return Handle(args, false, context, launcher, prerequisite: (_, _) => guidance);
        Console.Error.WriteLine(guidance);
        Hint(args, context, launcher);
        return 2;
    }

    private static int BadHelp(string[] args, string[] context, bool? launcher)
    {
        Console.Error.WriteLine("Unknown help topic or invalid arguments. Check the syntax below.");
        Show(Append(context, Topic(args, launcher)), Console.Error);
        return 2;
    }

    private static string[] Topic(string[] args, bool? launcher) =>
        Forms.FirstOrDefault(form => InMode(form, launcher) && Starts(args, form.Words))?.Words ?? Nearest(args, launcher);

    internal static void Hint(string[] args, string[] context, bool? launcher = false)
    {
        Console.Error.WriteLine("Check the command syntax and prerequisites:");
        Show(Append(context, Topic(args, launcher)), Console.Error);
    }

    internal static int Reject(string status, string[] args, string[] context, bool json)
    {
        var http = status == "unavailable-or-invalid-input" ? 503 : status.StartsWith("interactive-", StringComparison.Ordinal) ? 403 : 400;
        if (json) Console.WriteLine(FormattableString.Invariant($"{{\"version\":1,\"status\":\"{status}\",\"httpStatus\":{http},\"data\":null}}"));
        else Console.WriteLine(FormattableString.Invariant($"STATUS\t{status}\nHTTP\t{http}"));
        Hint(args, context);
        return http == 403 ? 5 : 2;
    }

    internal static int ManagedWorkspaceDenied(string[] args, bool json, bool malformed)
    {
        if (json) Console.WriteLine("{\"version\":1,\"status\":\"workspace-denied\",\"httpStatus\":0,\"data\":null}");
        else Console.Error.WriteLine("Workspace selection denied; no command was sent.");
        Console.Error.WriteLine(malformed
            ? "Correct --workspace: supply a nonzero workspace UUID in 8-4-4-4-12 form. Use workspace list in an authorized session to find the ID."
            : "Run workspace list in an authorized session to find an authorized workspace. If the intended workspace is missing, contact your deployment administrator.");
        Hint(args, []);
        return 5;
    }

    internal static async Task<int?> SelectManagedWorkspaceAsync(EngineerClient client, Guid workspace, string[] args, bool json)
    {
        if (await client.SelectWorkspaceAsync(workspace)) return null;
        return ManagedWorkspaceDenied(args, json, malformed: false);
    }

    // Called after local sign-in with the workspace list already fetched. A
    // denied selection still stops execution; an absent default does not.
    internal static async Task<int?> SelectLocalDefaultWorkspaceAsync(EngineerClient client,
        System.Text.Json.JsonElement page, string[] args, Func<string, int> failure)
    {
        if (page.TryGetProperty("defaultPersonalWorkspace", out var personal) && personal.ValueKind == System.Text.Json.JsonValueKind.String &&
            Guid.TryParseExact(personal.GetString(), "D", out var workspace))
        {
            if (await client.SelectWorkspaceAsync(workspace)) return null;
            var exit = failure("The personal workspace is no longer authorized.");
            Console.Error.WriteLine("If you have managed access, run workspace list in an authorized managed session. Contact your deployment administrator to restore or update the local default workspace.");
            Hint(args, ["local"]);
            return exit;
        }
        // No default was supplied. Leave the workspace unselected; the client
        // can still execute session controls and workspace-free commands.
        return null;
    }

    internal static bool NeedsSelectedWorkspace(string[] args) =>
        args is not (["logout"] or ["workspace", _]) &&
        !EngineerClient.AllowsWorkspaceFreeCommand(args, includeTrailingOptions: true);

    internal const string BootstrapWorkspaceGuidance =
        "Local --owner bootstrap does not select a default workspace. Omit --owner bootstrap to use an ordinary local session. If no default workspace is available, open the local terminal session, run workspace list, and select an authorized workspace with workspace WORKSPACE.";

    internal const string ManagedExportPrerequisite =
        "Managed export requires a private HTTPS loopback origin and --loopback-ca PEM before --origin. Use 127.0.0.1 and an absolute PEM path.";

    internal const string ExitSessionOnlyGuidance =
        "Enter exit at the confluxor> prompt, not as a one-shot command.";

    private const string SessionWorkspaceGuidance =
        "No workspace is selected. Run workspace list to find an authorized workspace, then run workspace WORKSPACE with its UUID.";

    internal static async Task<int> RunSessionAsync(EngineerClient client, bool localAccount, bool canExportOverPrivateLoopback)
    {
        Console.Error.WriteLine(localAccount
            ? "Connected to the personal installation. Exit closes this session."
            : "Signed in for this process only. Select a workspace. logout clears the session; exit closes it.");
        Console.Error.WriteLine("Type help or help COMMAND for syntax. The prompt splits on spaces and does not interpret quotes.");
        while (true)
        {
            Console.Error.Write("confluxor> ");
            var line = Console.ReadLine();
            if (line is null || string.Equals(line.Trim(), "exit", StringComparison.OrdinalIgnoreCase))
            {
                client.Logout();
                return 0;
            }
            var command = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (command.Length == 0) continue;
            var leadingHelp = command[0] == "help";
            var helpTarget = leadingHelp ? command[1..] : command;
            // Only the prompt's exit control uses case-insensitive lookup.
            // Keep the original tokens for ordinary client dispatch.
            if (helpTarget.Length > 0 && helpTarget[0] != "exit" &&
                string.Equals(helpTarget[0], "exit", StringComparison.OrdinalIgnoreCase))
                helpTarget = ["exit", .. helpTarget[1..]];
            if (Handle(helpTarget, leadingHelp, [], prerequisite: (target, complete) =>
            {
                if (!complete || target is ["exit"]) return null;
                if (client.Workspace == Guid.Empty && NeedsSelectedWorkspace(target))
                    return SessionWorkspaceGuidance;
                if (!canExportOverPrivateLoopback && target is ["run", "export-intent", ..])
                    return "Export requires a session connected to the private HTTPS loopback management endpoint using the approved management CA. Open an eligible session and select an authorized workspace.";
                return null;
            }) is not null) continue;

            // A syntax hint supplements the client's result; it never replaces
            // the client's validation, authorization or confirmation sequence.
            var hadNoWorkspace = client.Workspace == Guid.Empty;
            var exit = await client.ExecuteAsync(command, machine: false, json: false, confirm: prompt =>
            {
                Console.Error.WriteLine(prompt);
                return Task.FromResult(Console.ReadLine());
            });
            if (exit is 2 or 4 or 5)
            {
                var recovery = exit == 2 && hadNoWorkspace && client.IsSignedIn &&
                    NeedsSelectedWorkspace(command) && Check(command) is null
                    ? SessionWorkspaceGuidance
                    : CommandFailureRecovery(client, command, exit, machine: false);
                if (recovery is not null) Console.Error.WriteLine(recovery);
                Hint(command, []);
            }
            if (!client.IsSignedIn) return exit;
        }
    }

    // These exit codes group several results. Give a next step without
    // inferring a specific service outcome or repeating the command.
    private static string? CommandFailureRecovery(EngineerClient client, string[] args, int exit, bool machine, bool local = false)
    {
        if (!client.IsSignedIn)
        {
            if (!machine) return "Open a new session with the approved launcher to sign in again.";
            return local
                ? "Sign in again with the approved local launcher and prepared profile. Check the status of any pending change before resubmitting it."
                : "Obtain a fresh authorized credential and supply it on redirected stdin. Check the status of any pending change before resubmitting it.";
        }
        if (exit == 4)
            return "Check the current status and revision using a read-only command before attempting the change again. Do not retry an uncertain change blindly.";
        return ResourceRecovery(args) ?? (exit == 5
            ? "Verify that your account has the access required for this command. If access is unclear, contact your deployment administrator."
            : null);
    }

    private static string? ResourceRecovery(string[] args) => args switch
    {
        ["task", "show", ..] => "Use task list in the intended authorized workspace to verify the task ID. If access is unclear, contact your deployment administrator.",
        ["project", "list", ..] => "Use workspace list in an authorized session to verify the workspace. If access is unclear, contact your deployment administrator.",
        ["workspace", _] => "Use workspace list to find an authorized workspace. If the intended workspace is missing, contact your deployment administrator.",
        _ => null
    };

    internal static async Task<int> ExecuteOneShotAsync(EngineerClient client, string[] args, bool json, bool local,
        bool managedPrivateLoopback, bool bootstrapOwner = false)
    {
        // Local dispatch reaches this point only after default discovery (a
        // denied selection returns earlier), or after deliberately skipping it
        // in bootstrap owner mode. Let the client emit its workspace gate result.
        var localNeedsWorkspace = local && client.IsSignedIn &&
            client.Workspace == Guid.Empty && NeedsSelectedWorkspace(args);
        var exit = await client.ExecuteAsync(args, machine: true, json: json);
        if (exit is 2 or 4 or 5)
        {
            // Exit codes group several outcomes. Offer checks, not a diagnosis;
            // leave the client's result untouched and never retry here.
            if (exit == 2 && localNeedsWorkspace && client.IsSignedIn)
            {
                Console.Error.WriteLine(bootstrapOwner ? BootstrapWorkspaceGuidance :
                    "No default personal workspace is available. Run bootstrap status with the same local profile to check onboarding readiness. Follow the approved onboarding procedure (#42) or contact your deployment administrator. To use an existing workspace, open the local terminal session, run workspace list, and select an authorized workspace with workspace WORKSPACE.");
                Hint(args, ["local"]);
                return exit;
            }
            var nextStep = CommandFailureRecovery(client, args, exit, machine: true, local: local) ?? (args switch
            {
                ["run", "export-intent", _, ..] when exit == 2 && !local && !managedPrivateLoopback => ManagedExportPrerequisite,
                ["run", "intent", _, _, _, _, _, "prompt", _, ..] when exit == 2 =>
                    "Check PROMPT_FILE and use at most --poll 1. If the inputs are valid, check the service and command status before retrying.",
                ["questions", "answer", _, _, ..] when exit == 2 =>
                    "Check ANSWER_FILE and use at most --poll 1. If the inputs are valid, check the service and command status before retrying.",
                _ => "Check the command inputs, installation and account access. For a change, verify its current status before attempting it again."
            });
            Console.Error.WriteLine(nextStep);
            Hint(args, local ? ["local"] : []);
        }
        return exit;
    }

    // This check does not read input files, acquire credentials or dispatch. The
    // authoritative client still enforces authorization, validates files and sends requests.
    internal static string? Check(string[] args, bool launcher = false) => CheckSyntax(args, launcher, forHelp: false);

    private static bool HasPollSuffix(string[] args) => args.Length > 2 && args[^2] == "--poll";

    private static bool TryReadPoll(string[] args, out int poll)
    {
        poll = 1;
        return HasPollSuffix(args) && int.TryParse(args[^1], out poll) && poll is >= 1 and <= 20;
    }

    private static bool AllowsPagingSuffix(string[] args) =>
        args is not ["project", "create" or "set-member" or "save-profile", ..] and not ["run", "intent", ..];

    private static bool IsPagingOption(string word) => word is "--after" or "--after-version" or "--before" or "--limit";

    private static bool HasPagingSuffix(string[] args) =>
        args.Length >= 4 && AllowsPagingSuffix(args) && IsPagingOption(args[^2]);

    private static string? CheckSyntax(string[] args, bool launcher, bool forHelp)
    {
        var poll = 1;
        var hasPoll = !launcher && TryReadPoll(args, out poll);
        if (hasPoll) args = args[..^2];
        var paging = new HashSet<string>(StringComparer.Ordinal);
        while (!launcher && HasPagingSuffix(args))
        {
            var key = args[^2];
            var value = args[^1];
            var valid = key switch
            {
                "--after" => Id(value),
                "--after-version" => Number(value, 0),
                "--before" => Number(value, 1),
                _ => int.TryParse(value, out var limit) && limit >= 1 &&
                    limit <= (args is ["observe", "run-governance", ..] ? 25 : 100)
            };
            if (!valid || !paging.Add(key)) return "invalid-pagination";
            args = args[..^2];
        }
        // Pagination is checked on the stripped argument shape, before positional
        // validation. A known prefix alone is not a pageable shape.
        char PageFlag(string key) => key switch
            { "--after" => 'a', "--after-version" => 'v', "--before" => 'b', _ => 'l' };
        var pageableShape = paging.Count == 0;
        foreach (var form in Forms)
        {
            if (form.Launcher != launcher || (form.SessionOnly && !forHelp) || !Starts(args, form.Words) ||
                !Match(form.Parameters, args[form.Words.Length..], out var fields) ||
                paging.Any(key => !form.Paging.Contains(PageFlag(key)))) continue;
            pageableShape = true;
            if (form.Direct && hasPoll) continue;
            // Help checks path spelling only. Leave ordinary file I/O, errors,
            // and their precedence to the existing launcher and client.
            if (forHelp && fields.Any(field => IsFileOperand(field.Key) && field.Value[0].Length == 0))
                continue;
            // These guards are part of route selection, not the encoder contract.
            if (args is ["workspace", "allowance", var allocation, var funding, _, _] &&
                (!Id(allocation) || funding is not ("MeteredMonetary" or "PrepaidMonetaryCredit"))) continue;
            if (args is ["workspace", "set-governance-delegation", var principal, var rule, ..] &&
                (!Id(principal) || !Id(rule))) continue;
            if (!Validate(fields, args))
            {
                if (form.Kind == "E") return "unavailable-or-invalid-input";
                continue;
            }
            // A full help target must use a valid write poll count. Ordinary
            // one-shot preflight must instead preserve the client's earlier
            // confirmation refusal or file validation, without opening files.
            var defersPollCheck = form.Kind == "I" || fields.ContainsKey("PROMPT_FILE") || fields.ContainsKey("ANSWER_FILE");
            return hasPoll && poll > 1 && !form.ReadOnly && (forHelp || !defersPollCheck)
                ? "invalid-poll" : null;
        }
        if (!pageableShape) return "invalid-pagination";
        // These client patterns accept a variadic tail and let the encoder reject it.
        if (args is ["platform", "allocation", "metered" or "prepaid", _, ..] or
            ["platform", "stage", _, _, _, ..]) return "unavailable-or-invalid-input";
        return "invalid-command";
    }

    private static bool Match(string[] parameters, string[] values, out Dictionary<string, string[]> fields,
        HashSet<int>? literalMarkers = null, HashSet<int>? positionalMarkers = null, HashSet<int>? opaqueOptions = null)
    {
        fields = new(StringComparer.Ordinal);
        var offset = 0;
        foreach (var parameter in parameters)
        {
            var name = parameter.TrimEnd('?', '*');
            if (parameter.EndsWith('*'))
            {
                // Bind list operands before validation, including model digests
                // and the WORDS and BYTES slots of input-limit triples. Let the
                // encoder report invalid values, duplicates, and incomplete triples.
                if (literalMarkers is not null && name is ("DISABLED_PROVIDER" or "PROVIDER" or "LIMITS" or "MODEL_REF"))
                    for (var index = offset; index < values.Length; index++)
                        if (Marker(values[index])) literalMarkers.Add(index);
                // Expiry is one optional slot, though the encoder receives
                // the whole tail to reject extras. Track the slot even when
                // option stripping leaves a lone marker at that position.
                if (name == "EXPIRES_UTC" && offset < values.Length && Marker(values[offset]))
                    positionalMarkers?.Add(offset);
                fields[name] = values[offset..];
                return true;
            }
            if (parameter.EndsWith('?'))
            {
                if (offset == values.Length) continue;
                if (name is "ISSUER_CA" or "OWNER_PURPOSE")
                {
                    // Bind the option's value before checking for trailing operands.
                    if (values[offset] != (name == "ISSUER_CA" ? "--issuer-ca" : "--owner")) return false;
                    offset++;
                }
            }
            if (offset == values.Length) return false;
            var value = values[offset];
            // Record fixed positional slots, including optional cursors and
            // literal selectors, before checking the supplied value.
            if (positionalMarkers is not null && Marker(value)) positionalMarkers.Add(offset);
            if (char.IsAsciiLetterLower(name[0]) || name is "Build" or "--supersedes") { if (value != name) return false; }
            else fields[name] = [value];
            // In fixed provider slots, help is a valid alias, but -h and --help
            // cannot be aliases and still work for contextual help. Once a token
            // is in a WORDS or BYTES slot, leave validation to the encoder.
            var opaque = IsFileOperand(name) || name is "OWNER_PURPOSE" or "CONTAINER" or "NAME" or "DISPLAY_NAME" or "TASK_REVISION";
            if (opaque && (value == "--poll" || IsPagingOption(value))) opaqueOptions?.Add(offset);
            if (Marker(value) && (opaque || name is "WORDS" or "BYTES" ||
                value == "help" && name is ("MODEL_PROVIDER" or "PROVIDER" or "PROVIDERS_CSV") ||
                parameter.EndsWith('?') && offset + 1 < values.Length))
                literalMarkers?.Add(offset);
            offset++;
        }
        return offset == values.Length;
    }

    private static bool Validate(Dictionary<string, string[]> fields, string[] args)
    {
        try
        {
            // Use the production pure encoders where they own the input contract.
            if (args is ["platform", "allocation", _, _, ..]) { FundingAllocation.Encode(args[3..]); return true; }
            if (args is ["platform", "ceiling", var op, var account, var version, var amount]) { FundingCeiling.Encode(op, account, version, amount); return true; }
            if (args is ["platform", "plan", var revision, var admission, var dispatch, var publication, .. var disabled])
            { StopPolicyPlan.Encode(revision, admission, dispatch, publication, disabled); return true; }
            if (args is ["platform", "stage", var stageOp, var stageVersion, var baseline, .. var proposed])
            { StopPolicyPlan.Transition(stageOp, stageVersion, baseline, "0", proposed); return true; }
            if (args is ["platform", "activate" or "rollback", var change, var expected, var basis, var source])
            { StopPolicyPlan.Transition(change, expected, basis, source, null); return true; }
            if (args is ["platform", "engineering" or "telemetry-profile" or "provider-config", "stage" or "activate" or "rollback", var generationOp, var generationVersion, var generationInventory, var target])
            { StopPolicyPlan.EngineeringGeneration(args[2], generationOp, generationVersion, generationInventory, target); return true; }
            if (args is ["platform", "provider-config", "plan", var planVersion, var planInventory, var planTarget])
            { StopPolicyPlan.ProviderConfiguration(null, planVersion, planInventory, planTarget, null); return true; }
            if (args is ["platform", "provider-config", "stage", var configOp, var configVersion, var configInventory, var generation, var proof])
            { StopPolicyPlan.ProviderConfiguration(configOp, configVersion, configInventory, generation, proof); return true; }
            if (args is ["platform", "provider-registration", "declare" or "activate", var registrationOp, var registrationVersion,
                var inventory, var registrationBase, var provider, var action, var registrationTarget, .. var receipt])
            { ProviderRegistrationCommand.Encode(registrationOp, registrationVersion, inventory, registrationBase, provider, action, registrationTarget,
                receipt.Length == 0 ? null : receipt[0], receipt.Length == 0 ? null : receipt[1]); return true; }
            // Encoders taking a workspace ID need a nonempty scope for local
            // syntax validation. This value is never used to send a request.
            var scope = Guid.Parse(Id1);
            if (args is ["platform", "routing" or "execution", "declare" or "activate", var routeOp, var ledger,
                var routeInventory, var routeBase, var routeTarget, .. var declaration])
            {
                if (declaration.Length == 0) EngineeringRoutingCommand.Encode(routeOp, ledger, routeInventory, routeBase, routeTarget);
                else EngineeringRoutingCommand.Encode(routeOp, ledger, routeInventory, routeBase, routeTarget, declaration[0], declaration[1]);
                return true;
            }
            if (args is ["platform", "provider-config", "input-limits", "set", var inputOp, var inputRevision, var alias, var words, var bytes])
            { SubscriptionInputLimitCommand.Installation(inputOp, inputRevision, alias, words, bytes, out _); return true; }
            if (args is ["workspace", "provider-input-limits", var limitsOp, var limitsRevision, var installation, var effective, .. var limits])
            { SubscriptionInputLimitCommand.Workspace(scope, limitsOp, limitsRevision, installation, effective, limits, out _); return true; }
            if (args is ["workspace", "restrict-providers", var providerOp, var providerRevision, var providerInstallation, .. var providers])
            { WorkspaceProviderCommand.Encode(providerOp, providerRevision, providerInstallation, providers); return true; }
            if (args is ["workspace", "restrict-routing", var routingOp, var routingRevision, var routingInstallation, var fallbacks,
                var providerCsv, var fundingCsv, .. var models])
            { WorkspacePolicyCommand.Routing(scope, routingOp, routingRevision, routingInstallation, fallbacks, providerCsv, fundingCsv, models, out _); return true; }
            if (args is ["workspace", "change-provider-delegation", var delegationOp, var recipient, var revisionArg, var grant,
                var disposition, .. var expiry])
            { WorkspaceDelegationCommand.Encode(scope, delegationOp, recipient, revisionArg, grant, disposition, expiry, out _); return true; }
            if (args is ["workspace", "set-governance-delegation", var principal, var rule, var governanceOp, var governanceRevision,
                var grantRevision, var policyVersion, var policyDigest, var state, .. var governanceExpiry])
            {
                WorkspacePolicyCommand.Governance(scope, Guid.Parse(principal), Guid.Parse(rule), governanceOp,
                    governanceRevision, grantRevision, policyVersion, policyDigest, state, governanceExpiry, out _);
                return true;
            }
            if (args is ["workspace", "rename", var renameOp, var renameRevision, var renamePolicy, var displayName])
            { WorkspaceDisplayName.Encode(renameOp, renameRevision, renamePolicy, displayName); return true; }
            if (!fields.All(field => Valid(field.Key, field.Value))) return false;
            string? Value(string key) => fields.TryGetValue(key, out var value) ? value[0] : null;
            if (Value("PROFILE_OR_NEW") is { } p && (p == "new") != (long.Parse(Value("PROJECT_REVISION")!, Culture) == 0)) return false;
            if (Value("DELEGATE") is { } delegated && Value("ASSIGNEE") is var assignee &&
                (assignee == "none" || string.Equals(delegated, assignee, StringComparison.OrdinalIgnoreCase))) return false;
            if (Value("FROM_DAY") is { } from && Value("UNTIL_DAY") is { } until &&
                DateOnly.ParseExact(until, "yyyy-MM-dd", Culture).DayNumber - DateOnly.ParseExact(from, "yyyy-MM-dd", Culture).DayNumber is not (> 0 and <= 31)) return false;
            if (Value("LIMIT_USD") is { } limit && Value("OPENING_USD") is { } opening)
                FundingCeiling.ParseUsd(opening, FundingCeiling.ParseUsd(limit, 1_000_000_000_000m));
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    private static bool Valid(string name, string[] values)
    {
        if (name == "LIMITS") return values.Length % 3 == 0 && values.Length <= 192 &&
            Distinct(values.Where((_, i) => i % 3 == 0)) && values.Select((value, i) =>
                i % 3 == 0 ? Reference(value) : Number(value, 1, SubscriptionInputLimitCommand.Maximum)).All(ok => ok);
        if (name is "MODEL_REF" or "PROVIDER" && (values.Length > 64 || !Distinct(values))) return false;
        return values.All(value => name switch
        {
            _ when IsUuidOperand(name) => Id(value),
            "PROFILE_OR_NEW" => value == "new" || Id(value),
            "INVENTORY" or "BASE_REVISION" or "MODEL_REF" or "GRANT_SHA256" or "INSTALLATION_SHA256" or "POLICY_SHA256" or
            "PLAN_SHA256" or "REFERENCE_SHA256" or "RECEIPT_SHA256" => value.Length == 64 && value.All(char.IsAsciiHexDigitLower),
            "DIGEST" => value.Length == 64 && value.All(char.IsAsciiHexDigit),
            "APPLY_DIGEST" => value.Length == 64 && value.All(char.IsAsciiHexDigitUpper),
            "NAME" => Plain(value, 120) && value == value.Trim(),
            "DISPLAY_NAME" => value.Length is > 0 and <= 128,
            "TASK_REVISION" or "CONTAINER" => Plain(value, 256),
            "PROFILE_REVISION" => Number(value, 1, long.MaxValue - 1),
            "PROJECT_REVISION" or "ACCOUNT_VERSION" => Number(value, 0, long.MaxValue - 1),
            "REVISION" or "VERSION" or "SEQUENCE" or "LIFECYCLE_SOURCE" => Number(value, 0),
            "SOURCE_VERSION" => Number(value, 1),
            "POLICY_VERSION" => Number(value, 1, 1024),
            "AFTER_POLICY_VERSION" => Number(value, 0, 1024),
            "WORDS" or "BYTES" => Number(value, 1, SubscriptionInputLimitCommand.MaximumStored),
            "BACKLOG_REVISION" => value.Split(':') is [var version, var mapping] &&
                Number(version, 0, long.MaxValue - 1) && Number(mapping, 0, long.MaxValue - 1),
            "ASSIGNEE" => value == "none" || Id(value),
            "MAINTENANCE_EPOCH" => Number(value, 0),
            "VISIBILITY" => value is "personal" or "shared",
            "MEMBER_ACTION" => value is "grant" or "revoke",
            "MODE" => value is "Analyze" or "Assist" or "Build",
            "FALLBACKS" => value is "0" or "1",
            "DISPOSITION" => value is "active" or "withdrawn",
            "EXPIRES_UTC" => Regex.IsMatch(value, @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?Z\z") && Utc(value),
            "FROM_UTC" or "TO_UTC" => Utc(value),
            "FROM_DAY" or "UNTIL_DAY" => Day(value, out _),
            "WEEK" => Day(value, out var day) && day.DayOfWeek == DayOfWeek.Monday,
            "PROVIDER" => Reference(value),
            "MODEL_PROVIDER" => value.Length <= 80 && Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"),
            "PROVIDERS_CSV" => Csv(value, 64, Reference),
            "FUNDING_CSV" => Csv(value, 4, item => item is "Local" or "Subscription" or "MeteredMonetary" or "PrepaidMonetaryCredit"),
            "FUNDING" => value is "MeteredMonetary" or "PrepaidMonetaryCredit",
            "HISTORY_CURSOR" => value.Length is > 0 and <= 80 && value.Split('.') is [var ticks, "0" or "1", var request, var ordinal] &&
                ticks.Length <= 19 && ticks.All(char.IsAsciiDigit) && ordinal.Length <= 19 && ordinal.All(char.IsAsciiDigit) &&
                Guid.TryParseExact(request, "N", out var id) && id != Guid.Empty,
            "OWNER_PURPOSE" => value is "bootstrap" or "exception",
            "LOOPBACK_ORIGIN" => Uri.TryCreate(value, UriKind.Absolute, out var uri) && EngineerClient.ValidOrigin(uri) && uri.Host == "127.0.0.1",
            // File paths (including flag-like file names) are opaque operands.
            _ => true
        });
    }

    private static bool IsFileOperand(string name) => name is
        "REGISTRATION" or "ISSUER_CA" or "PROMPT_FILE" or "ANSWER_FILE" or "OUTCOME_FILE";

    private static bool IsUuidOperand(string name) => name is
        "OWNER" or "WORKSPACE" or "PROJECT" or "PROFILE" or "PRINCIPAL" or "MEMBER" or "TASK" or "RUN" or "NEW_RUN" or "EXPECTED_RUN" or
        "RULE" or "POLICY" or "GRANT" or "JOB" or "DISPATCH" or "RECEIPT" or "ACCOUNT" or "ALLOCATION" or "OPERATION" or
        "INTENT_OPERATION" or "QUALIFICATION_OPERATION" or "PREDECESSOR_RUN" or "DELEGATE" or
        "BASE" or "TARGET" or "DECLARATION" or "GENERATION" or "CREDENTIAL_VERSION" or "CONNECTION";
    private static bool Id(string value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty;
    private static bool Plain(string value, int max) => value.Length > 0 && value.Length <= max && !value.Any(char.IsControl);
    private static bool Number(string value, long min, long max = long.MaxValue) =>
        long.TryParse(value, NumberStyles.None, Culture, out var number) && number >= min && number <= max;
    private static bool Day(string value, out DateOnly day) => DateOnly.TryParseExact(value, "yyyy-MM-dd", Culture, DateTimeStyles.None, out day);
    private static bool Utc(string value) => DateTimeOffset.TryParse(value, Culture, DateTimeStyles.None, out var date) && date.Offset == TimeSpan.Zero;
    private static bool Reference(string value) => value.Length <= 128 && Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._:/-]*\z");
    private static bool Distinct(IEnumerable<string> values) => values.Distinct(StringComparer.Ordinal).Count() == values.Count();
    private static bool Csv(string value, int max, Func<string, bool> check)
    {
        if (value == "-") return true;
        var items = value.Split(',');
        return items.Length <= max && Distinct(items) && items.All(check);
    }

    private static readonly Dictionary<string, string> Groups = new(StringComparer.Ordinal)
    {
        ["local"] = "Use a prepared local installation profile or open its interactive shell.",
        ["bootstrap"] = "Check first-run setup and create an authorized personal workspace.",
        ["workspace"] = "Find workspaces and inspect settings, providers and allowances.",
        ["project"] = "List or create projects; inspect members and execution profiles.",
        ["task"] = "Find tasks and their current revisions.",
        ["run"] = "Submit an intent, check execution and review its output.",
        ["questions"] = "Find and answer clarification requests.",
        ["candidate"] = "Review candidates and manage separately authorized publication.",
        ["report"] = "Read activity and financial reports or record reviewed outcomes.",
        ["source"] = "Inspect or synchronize an authorized work source.",
        ["assist"] = "Continue a waiting run.",
        ["observe"] = "Inspect run evidence, governance and operational metrics.",
        ["recovery"] = "Inspect and resolve reconciliation cases.",
        ["platform"] = "Inspect or administer installation providers, funding and policy.",
    };

    private static int HelpWidth(TextWriter output)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("COLUMNS"), out var columns))
            return Math.Clamp(columns, 40, 120);
        var descriptor = ReferenceEquals(output, Console.Out) && !Console.IsOutputRedirected ? 1 :
            ReferenceEquals(output, Console.Error) && !Console.IsErrorRedirected ? 2 : -1;
        if (descriptor < 0) return 80;

        try
        {
            var width = 0;
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
            {
                // TIOCGWINSZ queries the actual destination, even when the other
                // standard stream is redirected or attached to a different tty.
                nuint request = OperatingSystem.IsLinux() ? (nuint)0x5413 : (nuint)0x40087468;
                var result = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? ReadDarwinArm64WindowSize(descriptor, request, 0, 0, 0, 0, 0, 0, out var size)
                    : ReadWindowSize(descriptor, request, out size);
                if (result == 0) width = size.Columns;
            }
            else if (OperatingSystem.IsWindows())
            {
                var handle = GetStdHandle(descriptor == 1 ? -11 : -12);
                if (GetConsoleScreenBufferInfo(handle, out var info)) width = info.Right - info.Left + 1;
            }
            if (width > 0) return Math.Clamp(width, 40, 120);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        catch (PlatformNotSupportedException) { }
        return 80;
    }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct TerminalWindowSize
    {
        [FieldOffset(2)] internal ushort Columns;
    }

    [DllImport("libc", EntryPoint = "ioctl")]
    private static extern int ReadWindowSize(int descriptor, nuint request, out TerminalWindowSize size);

    // Darwin ARM64 passes ioctl's variadic pointer in the first stack slot.
    // Fill x2–x7 in this fixed-signature call so the pointer lands there, not in
    // x2. The two actual fixed arguments still arrive in x0 and x1.
    [DllImport("libc", EntryPoint = "ioctl")]
    private static extern int ReadDarwinArm64WindowSize(int descriptor, nuint request,
        nuint x2, nuint x3, nuint x4, nuint x5, nuint x6, nuint x7, out TerminalWindowSize size);

    [StructLayout(LayoutKind.Explicit, Size = 22)]
    private struct ConsoleBufferInfo
    {
        [FieldOffset(10)] internal short Left;
        [FieldOffset(14)] internal short Right;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetStdHandle(int descriptor);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleScreenBufferInfo(IntPtr handle, out ConsoleBufferInfo info);

    internal static int Show(string[] topic, TextWriter output)
    {
        var width = HelpWidth(output);
        void Line(string text = "")
        {
            var line = "";
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + word.Length + 1 > width) { output.WriteLine(line); line = "  "; }
                if (word.Length > width - 2)
                {
                    if (line.Trim().Length > 0) output.WriteLine(line);
                    var remaining = word.AsSpan();
                    while (remaining.Length > width - 2) { output.WriteLine("  " + remaining[..(width - 2)].ToString()); remaining = remaining[(width - 2)..]; }
                    line = "  " + remaining.ToString();
                }
                else line += (line.Length > 0 && line != "  " ? " " : "") + word;
            }
            output.WriteLine(line);
        }
        // Wrap shell commands only between arguments. In particular, a digest
        // wider than the available columns is safer intact than split in two.
        void Example(string label, IEnumerable<string> arguments)
        {
            Line(label);
            var line = "  ";
            foreach (var argument in arguments)
            {
                var word = Regex.IsMatch(argument, @"\A[A-Za-z0-9_./:@%+,=\-]+\z")
                    ? argument : "'" + argument.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
                if (line.Length > 2 && line.Length + 1 + word.Length + 2 > width)
                {
                    output.WriteLine(line + " " + '\\');
                    line = "  ";
                }
                line += (line.Length == 2 ? "" : " ") + word;
            }
            output.WriteLine(line);
        }
        void LocalUsage(string label)
        {
            Line(label + ": " + LocalShellSyntax);
            Line(label + ": " + LocalOneShotSyntax);
        }

        var local = topic is ["local", ..];
        if (local) topic = topic[1..];
        if (topic.Length == 0 && !local)
        {
            Line("Usage: confluxor help [TOPIC ...] | confluxor [--help | --version]");
            LocalUsage("Local launcher");
            Line("Managed launcher: " + ManagedLauncherSyntax);
            Line("Interactive login: confluxor [--loopback-ca PEM] login REGISTRATION [--issuer-ca PEM]");
            Line(); Line("Getting started (local)");
            Line("Select the prepared installation profile named by your operator. For example, if it is named confluxor-production, start with:");
            Example("Example:", ["confluxor", "local", "--profile", "confluxor-production", "bootstrap", "status"]);
            Line("In a terminal session, use workspace list, then workspace WORKSPACE if the intended workspace is not already selected. Use project list and project profiles to find IDs. For managed one-shot commands, pass --workspace UUID on each scoped invocation.");
            Line("Submit an intent: confluxor help run intent. Keep the operation UUID from the submission receipt and reuse it for source capture, execution and review.");
            Line("Capture source: confluxor help run capture-source. Use the run UUID from the same receipt as EXPECTED_RUN.");
            Line("After capture succeeds, execute only with the required authority and funded capacity: confluxor help run execute-intent.");
            Line("Review the result: confluxor help run review-intent. Review does not approve or publish the candidate.");
            Line(); Line("Everyday commands");
            foreach (var group in new[] { "local", "bootstrap", "workspace", "project", "task", "run", "questions", "candidate", "report" }) Line(group + " — " + Groups[group]);
            Line("balance / usage — Read balances and your activity.");
            Line(); Line("Advanced and administration");
            foreach (var group in new[] { "source", "assist", "observe", "recovery", "platform" }) Line(group + " — " + Groups[group]);
            Line("issuer-check / local-login — Verify issuer discovery or open an authorized loopback session.");
            Line("exit / logout — End the current session. Use help exit or help logout for details.");
            Line(); Line("Profiles, authority and flags");
            Line("Local uses a prepared ordinary Apple Silicon macOS account and its default or named profile. Managed users sign in with public registration via login. Automation uses --token-stdin with redirected input; never put credentials on the command line. --json goes before the command and does not grant authority.");
            Line(LoopbackCaGuidance);
            Line("Inspect platform capabilities, platform providers, platform provider-config and platform finance before requesting provider or funding changes. Ask the deployment administrator if setup or access is missing. Owner and financial actions require separate authority.");
            Line("Offline example: confluxor help run intent");
            return 0;
        }
        if (topic.Length == 0)
        {
            LocalUsage("Usage");
            Line(Groups["local"]);
            Line("--profile NAME selects the installation, not a project execution profile. Use the exact name from setup: 1–32 lowercase letters, digits or single hyphens; starts with a letter and ends alphanumeric. The name default is reserved and cannot be passed explicitly. Omit --profile to select the default installation.");
            Line("--owner bootstrap requests special onboarding authority, not ordinary workspace access. The first form opens an interactive shell and requires terminal input. The second runs one command and supports --json.");
            Example("Example:", ["confluxor", "local", "--profile", "confluxor-production", "bootstrap", "status"]);
            Line("In the local shell, use workspace list, then workspace WORKSPACE if the intended workspace is not already selected. Next: project list and project profiles. For provider and funding readiness see platform providers and platform finance.");
            Example("Offline help:", ["confluxor", "local", "--profile", "confluxor-production", "--help"]);
            return 0;
        }
        var path = string.Join(' ', topic);
        var forms = Forms.Where(form => form.Path == path).ToArray();
        var children = Forms.Where(form => form.Words.Length > topic.Length && Starts(form.Words, topic))
            .GroupBy(form => form.Words[topic.Length]).OrderBy(group => group.Key, StringComparer.Ordinal).ToArray();
        if (forms.Length == 0 || children.Length > 0)
            Line("Usage: confluxor help " + (local ? "local " : "") + path + " [TOPIC ...]");
        if (Groups.TryGetValue(path, out var description)) Line(description);
        if (children.Length > 0)
        {
            Line();
            Line("For arguments and examples: confluxor help " + (local ? "local " : "") + path + " SUBCOMMAND");
            Line("Commands:");
            foreach (var child in children)
            {
                var direct = child.FirstOrDefault(form => form.Words.Length == topic.Length + 1);
                Line(child.Key + " — " + (direct?.Description ?? "See subcommands for " + child.Key + "."));
            }
        }
        foreach (var form in forms)
        {
            var bootstrapOwner = path == "bootstrap personal-workspace";
            var localPrefix = "confluxor local [--profile NAME] " +
                (bootstrapOwner ? "--owner bootstrap " : "") + "[--json] ";
            var prefix = form.Launcher ? "confluxor " : form.Kind is "I" or "S" or "T" ? "" : localPrefix;
            if (path == "local-login") prefix = "confluxor --loopback-ca PEM ";
            if (path == "login") prefix = "confluxor [--loopback-ca PEM] ";
            var syntax = form.Parameters.Select(parameter => parameter switch
            {
                "ISSUER_CA?" => "[--issuer-ca PEM]", "OWNER_PURPOSE?" => "[--owner bootstrap|exception]",
                "LIMITS*" => "[PROVIDER WORDS BYTES]...", "EXPIRES_UTC*" => "[EXPIRES_UTC]",
                _ when parameter.EndsWith('?') => "[" + parameter[..^1] + "]",
                _ when parameter.EndsWith('*') => "[" + parameter[..^1] + "...]",
                _ => parameter
            });
            var commandSyntax = path + " " + string.Join(' ', syntax.Concat(Options(form)));
            var tokens = form.Words.Concat(form.Parameters.Where(parameter => !parameter.EndsWith('?') && !parameter.EndsWith('*'))
                .Select(parameter => Operands.TryGetValue(parameter, out var operand) ? operand.Example : parameter)).ToArray();
            var oneShot = OneShot(form);
            var managed = oneShot || form.Kind == "S";
            var workspaceFree = managed && EngineerClient.AllowsWorkspaceFreeCommand(tokens);
            Line(); Line("Usage: " + prefix + commandSyntax);
            if (form.Kind == "S")
                Line("Local usage: " + localPrefix + commandSyntax);
            if (managed)
            {
                var managedPrefix = path == "run export-intent" ? "confluxor --loopback-ca PEM --origin LOOPBACK_HTTPS_ORIGIN " :
                    "confluxor [--loopback-ca PEM] --origin HTTPS_ORIGIN ";
                Line("Managed usage: " + managedPrefix + (workspaceFree ? "[--workspace UUID] " : "--workspace UUID ") +
                    "--token-stdin [--json] " + commandSyntax);
                if (path == "run export-intent")
                    Line(ManagedExportPrerequisite + " Use the approved CA. A remote managed origin cannot export.");
            }
            else if (form.SessionOnly)
                Line(ExitSessionOnlyGuidance);
            else if (!form.Launcher)
                Line("Enter this command inside a terminal session opened with local, login or local-login, not as a managed one-shot command.");
            Line(form.Description);
            if (form.Parameters.Select(parameter => parameter.TrimEnd('?', '*')).Any(name =>
                name is "NAME" or "DISPLAY_NAME" or "CONTAINER" or "TASK_REVISION" or "PROMPT_FILE" or "ANSWER_FILE" or "OUTCOME_FILE"))
                Line("At the interactive prompt, arguments are split on spaces and quotes are not interpreted. Use values and paths without spaces.");
            if (path == "report outcome")
                Line("For example, put the reviewed file at outcome.json in the session's working directory and use outcome.json as OUTCOME_FILE.");
            if (path is "task assign" or "source sync" or "source reconcile" or "workspace allowance" or "recovery resolve" or
                "observe execution" or "observe financial" or "observe quality" or "observe providers")
                Line("Requires workspace administrator authority in the selected workspace. Selecting a workspace does not grant that authority.");
            if (path == "observe self-financial")
                Line("Active members can inspect their own charges in the selected workspace. For workspace-wide financial metrics, observe financial requires workspace administrator authority.");
            if (path == "platform queue")
                Line("Requires a current human installation grant and queue-read token scope. Neither this command nor its flags grant authority.");
            if (path == "platform create-workspace")
                Line("Requires a current installation grant to create team workspaces. From platform capabilities, use the revision for installation.workspaces.create as GRANT_SHA256. Neither this command nor its flags grant authority.");
            if (managed || path is "login" or "local-login") Line(LoopbackCaGuidance);
            if (path is "login" or "issuer-check") Line(IssuerCaGuidance);
            if (bootstrapOwner)
                Line("Use --owner bootstrap only if you are already authorized for onboarding; the flag does not grant authority. If you lack that authority, follow the approved onboarding procedure (#42) or contact your deployment administrator.");
            foreach (var parameter in form.Parameters)
            {
                var name = parameter.TrimEnd('?', '*');
                if (path == "workspace set-governance-delegation" && name == "DISPOSITION")
                    Line("DISPOSITION — active requires EXPIRES_UTC; withdrawn must omit it.");
                else if (Operands.TryGetValue(name, out var operand)) Line(name + " — " + operand.Meaning);
                if (name == "TO_ACCOUNT" && form.Parameters.Contains("FROM_ACCOUNT"))
                    Line("TO_ACCOUNT must differ from FROM_ACCOUNT.");
                if (parameter == "PROVIDER*") Line("Supply 0–64 distinct provider references, one per argument.");
                if (parameter == "LIMITS*")
                    Line("For this command, PROVIDERS_CSV is the effective provider list from workspace providers. Each PROVIDER in a limit triple must appear in that list and use the same reference format.");
            }
            if (form.Parameters.Select(parameter => parameter.TrimEnd('?', '*')).Any(name => IsUuidOperand(name) || name == "PROFILE_OR_NEW"))
                Line("IDs shown in examples are placeholders. UUID operands use the nonzero 8-4-4-4-12 form.");
            if (form.Paging != "-")
            {
                if (form.Paging.Contains('a'))
                    Line("--after UUID: use the nonzero 8-4-4-4-12 UUID cursor from the previous page.");
                if (form.Paging.Contains('v'))
                    Line("--after-version VERSION: use the event-version cursor from the previous page, a nonnegative signed 64-bit integer (0–9223372036854775807; decimal digits only).");
                if (form.Paging.Contains('b'))
                    Line("--before POSITIVE_CURSOR: use the retained decision cursor from the previous page, a positive signed 64-bit integer (1–9223372036854775807; decimal digits only).");
                if (form.Paging.Contains('l'))
                    Line(form.Path == "observe run-governance" ? "--limit N: integer page size, 1–25." : "--limit N: integer page size, 1–100.");
                Line("Pagination is optional. Use each flag at most once. Place pagination after operands and before --poll.");
            }
            if (form.Parameters.Any(parameter => parameter is "DISABLED_PROVIDER*" or "PROVIDER*" or "LIMITS*" or "MODEL_REF*"))
                Line("Help-shaped tokens in these list operands are literal arguments. For help with a complete invocation, put help before the launcher or command.");
            if (form.Parameters.Contains("DISABLED_PROVIDER*"))
                Line("Only a final --poll with a count in 1–20 is parsed as a poll option. For example, --poll help in the disabled-provider list supplies two provider IDs; it does not request help.");
            if ((oneShot || form.Kind == "I") && !form.ReadOnly)
                Line("Optional final --poll 1 makes a single attempt. Counts 2–20 are rejected for writes; polling never retries a write.");
            if (form.ReadOnly) Line("Read-only. Optional final --poll N (1–20) retries only a waiting read.");
            else if (!form.Direct) Line(form.Kind == "I" ? "Changes state; requires interactive review and confirmation. Not available in one-shot machine mode." :
                form.Kind == "X" ? "Changes state and may consume provider capacity or funds. Verify authority and limits first." :
                "Uses a write endpoint. Check current revisions, grants and any required approval before submitting; do not retry uncertain writes blindly.");
            if (oneShot)
                Line(workspaceFree ? "No selected workspace required. Sign in with capabilities for this command." : "Requires an authorized selected workspace. Find it with workspace list; local one-shot commands use the default personal workspace when available.");
            else if (form.Kind == "I")
                Line("Select an authorized workspace in the session. Find its ID with workspace list.");
            else if (form.Kind == "S")
                Line(path == "workspace"
                    ? "Managed mode requires an authorized --workspace UUID to start. A one-shot workspace selection does not persist to later invocations, whether launched locally or in managed mode. Pass --workspace on each scoped managed invocation."
                    : "Managed mode requires an authorized --workspace UUID to start. One-shot logout only clears that process's session, whether launched locally or in managed mode. It does not change later invocations, revoke the supplied credential or sign out other sessions.");
            var examplePrefix = path == "local-login" ? "confluxor --loopback-ca /absolute/path/to/management-ca.pem " :
                form.Launcher ? "confluxor " : form.Kind is "I" or "S" or "T" ? "" :
                bootstrapOwner ? "confluxor local --owner bootstrap " : "confluxor local ";
            if (form.Kind is "I" or "S" or "T")
            {
                Line(form.Kind switch
                {
                    "I" => "Example (session input; syntax only; do not submit sample changes):",
                    "T" => "Example (session input; closes the session):",
                    _ => "Example (session input; substitute any IDs):"
                });
                // The session consumes one command per input line, not shell continuations.
                output.WriteLine("  " + string.Join(' ', tokens));
            }
            else
                Example(form.ReadOnly ? "Example (substitute your IDs):" : "Example (syntax only; do not submit sample changes):",
                    examplePrefix.Split(' ', StringSplitOptions.RemoveEmptyEntries).Concat(tokens));
        }
        Line(); Line("For launcher flags and managed sign-in: confluxor --help");
        return 0;
    }

    private static bool OneShot(Form form) => !form.Direct && form.Kind != "I";

    private static IEnumerable<string> Options(Form form)
    {
        if (form.Paging.Contains('a')) yield return "[--after UUID]";
        if (form.Paging.Contains('v')) yield return "[--after-version VERSION]";
        if (form.Paging.Contains('b')) yield return "[--before POSITIVE_CURSOR]";
        if (form.Paging.Contains('l')) yield return form.Path == "observe run-governance" ? "[--limit 1..25]" : "[--limit 1..100]";
        if (form.ReadOnly) yield return "[--poll 1..20]";
        else if (OneShot(form) || form.Kind == "I") yield return "[--poll 1]";
    }
}
