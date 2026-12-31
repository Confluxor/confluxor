using System.Globalization;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting.WindowsServices;
using Npgsql;
using Confluxor.Core.Observability;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.WorkSources;
using Confluxor.Worker.Workflows;
using Confluxor.Core;
using Confluxor.Core.Persistence;

namespace Confluxor.Worker.Management;

public static class ManagementHost
{
    public static async Task<int> RunAsync(ManagementIdentity? identity = null, IAtomicSchedulingStorage? scheduling = null,
        IEnumerable<WorkSourceAdapter>? workSources = null,
        Func<IAtomicSchedulingStorage, EngineeringWorkflowService>? workflowComposition = null,
        Func<IDraftPublisher>? rehearsalPublisher = null)
    {
        IDisposable? publisherLifetime = null;
        ProviderRegistry? engineeringProviders = null;
        string? startupStage = "runtime-configuration";
        using var shutdownBudget = new CancellationTokenSource();
        try
        {
            var operationConfiguration = ManagementOperationalConfiguration.Read(Environment.GetEnvironmentVariable);
            var epochPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CREDENTIAL_EPOCH_FILE");
            var epochPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CREDENTIAL_EPOCH_SHA256");
            if ((epochPath is null) != (epochPin is null))
                throw new InvalidOperationException("Credential epochs require an independently approved pin.");
            var epoch = epochPath is null ? null : new CredentialEpochFence(epochPath, epochPin!);
            var eligibilityPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_EXCEPTION_ELIGIBILITY_FILE");
            var eligibilityPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_EXCEPTION_ELIGIBILITY_SHA256");
            if ((eligibilityPath is null) != (eligibilityPin is null))
                throw new InvalidOperationException("Exception eligibility requires independent exact approval.");
            // Stock composition registers zero exception effects. Adding an effect requires trusted product composition.
            var eligibility = eligibilityPath is null ? null : new OperationExceptionRegistry(eligibilityPath, eligibilityPin!, []);
            var backend = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CREDENTIAL_BACKEND");
            if (backend == "stdin" && !Console.IsInputRedirected)
                return 2;
            var windowsService = OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService();
            if (windowsService && backend != "windows-file")
                throw new InvalidOperationException("The Windows service requires a private management grant file.");
            startupStage = "identity";
            var access = await Task.Run(() => LoadManagementAccess(backend)).WaitAsync(TimeSpan.FromSeconds(5));
            var identityPath = EpochArtifactMount.Identity(epoch);
            var recoveryRevocations = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_RECOVERY_REVOCATIONS_SHA256");
            if (recoveryRevocations is not null && (identity is not null || identityPath is null))
                throw new InvalidOperationException("Recovery requires a configured identity and authoritative revocation snapshot.");
            if (epoch?.Selects("oidc") == true)
            {
                if (identity is not null || identityPath is null)
                    throw new InvalidOperationException("The selected OIDC epoch requires its exact configured identity artifact.");
                identity = ManagementIdentity.LoadEpoch(identityPath, epoch, recoveryRevocations);
            }
            else identity ??= identityPath is null ? null : ManagementIdentity.LoadDeployed(identityPath, recoveryRevocations);
            LocalPersonalIdentity? personalIdentity = null;
            var localIdentityDirectory = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_DIRECTORY");
            // The disposable loopback database can exercise the installed personal
            // catalogue with its existing synthetic OIDC issuer. This selection is
            // unavailable to production and never substitutes for a native owner.
            var personalCatalogueRehearsal = Environment.GetEnvironmentVariable(
                "CONFLUXOR_MANAGEMENT_TEST_PERSONAL_CATALOGUE") == "enabled";
            if (localIdentityDirectory is { } localIdentity && !personalCatalogueRehearsal)
            {
                if (!OperatingSystem.IsMacOS() || identity is not null || epoch is not null ||
                    operationConfiguration.Deployment is not { } principal || workflowComposition is not null ||
                    rehearsalPublisher is not null || workSources is not null || scheduling is not null)
                    throw new InvalidOperationException("Select the installed native personal identity profile independently.");
                var accountBacked = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_IDENTITY_MODE") switch
                {
                    null or "account" => true,
                    "user-presence" => false,
                    _ => throw new InvalidOperationException("Unsupported native identity proof configuration."),
                };
                personalIdentity = LocalPersonalIdentity.Load(localIdentity, principal, accountBacked);
                identity = personalIdentity.Identity;
            }
            startupStage = "database";
            var databaseProfile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CLARIFICATION_DB");
            var rehearsalTls = databaseProfile == "portable-test-tls";
            var rehearsalDatabase = rehearsalTls || databaseProfile == "portable-test-loopback";
            if (personalCatalogueRehearsal && (!OperatingSystem.IsMacOS() ||
                databaseProfile != "portable-test-loopback" || identity is null || epoch is not null ||
                localIdentityDirectory is null || operationConfiguration.Deployment is null))
                throw new InvalidOperationException("Personal catalogue rehearsal requires the isolated loopback test database and pinned identity.");
            if (personalIdentity is not null && rehearsalDatabase && !rehearsalTls)
                throw new InvalidOperationException("Native personal identity requires verified PostgreSQL TLS.");
            var databaseEnabled = databaseProfile switch
            {
                null => false,
                "portable" or "portable-test-loopback" or "portable-test-tls" => true,
                _ => throw new InvalidOperationException("Unsupported clarification database profile.")
            };
            if ((databaseEnabled || scheduling is not null) && identity is null)
                throw new InvalidOperationException("Clarification requires verified API identity.");
            if (databaseEnabled && scheduling is not null)
                throw new InvalidOperationException("Select one clarification storage source.");
            if (!databaseEnabled && (epoch?.Selects("postgres-login") == true || epoch?.Selects("postgres-trust") == true))
                throw new InvalidOperationException("The selected PostgreSQL credential epoch requires a database.");
            await using var database = databaseEnabled ? CreateClarificationDatabase(rehearsalDatabase, windowsService, epoch, rehearsalTls) : null;
            var namePolicy = WorkspaceNameConfiguration.Read(Environment.GetEnvironmentVariable,operationConfiguration.Deployment);
            if (namePolicy != null && (database == null || identity == null || Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORKSPACES") != "enabled"))
                throw new InvalidOperationException("Workspace name ownership requires the durable workspace management topology.");
            scheduling ??= database is null ? null : new PostgreSqlOrchestrationPersistence(database,namePolicy);
            var deploymentConfiguration = operationConfiguration;
            using (var configurationDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                operationConfiguration = await deploymentConfiguration.AtStartup(
                    Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_STOP_POLICY_OWNER"),
                    scheduling as IInstallationStopPolicyStore, configurationDeadline.Token);
                if (scheduling is PostgreSqlOrchestrationPersistence runtimeStore &&
                    await runtimeStore.BindBuildRuntimeAsync(configurationDeadline.Token) is { Enabled: true } &&
                    (operationConfiguration.AdmissionEnabled || operationConfiguration.DispatchEnabled || operationConfiguration.PublicationEnabled))
                    throw new InvalidOperationException("Build maintenance requires a closed installation selection.");
            }
            if (eligibility is not null && (identity?.Owner is null || scheduling is not PostgreSqlOrchestrationPersistence))
                throw new InvalidOperationException("Exception eligibility requires durable evidence and separate owner identity.");
            var workspaceEnabled = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORKSPACES") switch
            {
                null => false,
                "enabled" => true,
                _ => throw new InvalidOperationException("Unsupported workspace profile.")
            };
            var membershipPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_RECOVERY_MEMBERSHIP_FILE");
            var membershipDigest = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_RECOVERY_MEMBERSHIP_SHA256");
            var recoveryCutoff = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_RECOVERY_CUTOFF_SHA256");
            var reconcileMembership = membershipPath is not null || membershipDigest is not null || recoveryCutoff is not null;
            if ((reconcileMembership && (!workspaceEnabled || database is null || recoveryRevocations is null || membershipPath is null)) ||
                (recoveryRevocations is not null && workspaceEnabled && !rehearsalDatabase && !reconcileMembership))
                throw new InvalidOperationException("Workspace recovery requires independent current membership authority.");
            if (recoveryRevocations is not null && workspaceEnabled && (deploymentConfiguration.AdmissionEnabled ||
                deploymentConfiguration.DispatchEnabled || deploymentConfiguration.PublicationEnabled))
                throw new InvalidOperationException("Recovered workspace startup requires closed effect fences.");
            var recoveredMembership = reconcileMembership
                ? RecoveredMembership.Load(membershipPath!, membershipDigest, recoveryCutoff) : null;
            var portalProfile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_PORTAL") ?? "operations";
            if (portalProfile is not ("operations" or "team" or "disabled"))
                throw new InvalidOperationException("Unsupported management portal profile.");
            if (portalProfile == "team" && !workspaceEnabled)
                throw new InvalidOperationException("The team portal requires workspace management.");
            var teamPortal = portalProfile == "team"
                ? TeamPortal.LoadRegistration(AbsolutePath("TEAM_PORTAL_FILE")) : null;
            var bootstrapWorkspace = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_BOOTSTRAP_WORKSPACE");
            var bootstrapAdmin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_BOOTSTRAP_ADMIN");
            if (recoveredMembership is not null && (bootstrapWorkspace is not null || bootstrapAdmin is not null))
                throw new InvalidOperationException("Recovered workspace authority cannot be provisioned from bootstrap settings.");
            if (workspaceEnabled && (scheduling is null || identity?.SupportsWorkspaceClients != true))
                throw new InvalidOperationException("Workspaces require atomic storage and trusted issuer clients.");
            if (workspaceEnabled && !WorkspaceApi.SupportsHostedMembership(scheduling))
                throw new InvalidOperationException("Workspace hosting requires authoritative membership and member-page reads and durable response delivery.");
            if (workflowComposition is not null && !workspaceEnabled)
                throw new InvalidOperationException("Engineering workflows require workspace management.");
            var projectsMode = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_ENGINEERING_PROJECTS");
            if (projectsMode is not null && (projectsMode is not ("shared-only" or "personal-and-shared") ||
                !workspaceEnabled || scheduling is not (IEngineeringProjectStore and IWorkspaceResponseDelivery)))
                throw new InvalidOperationException("Engineering projects require a supported policy, workspace identity and durable storage.");
            if (projectsMode is not null && scheduling is IEngineeringProjectStore configuredProjectStore)
            {
                using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if (!await configuredProjectStore.EngineeringProjectsAvailableAsync(probe.Token))
                    throw new InvalidOperationException("Engineering projects require the project profile schema and append-only runtime privileges.");
            }
            var profilePolicyPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_PROFILE_POLICY_FILE");
            var profilePolicyPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_PROFILE_POLICY_SHA256");
            if ((profilePolicyPath is null) != (profilePolicyPin is null) ||
                (profilePolicyPath is not null && projectsMode is null))
                throw new InvalidOperationException("Engineering profile policies require project management and both inventory settings.");
            startupStage = "bedrock-setup";
            var bedrockHostConfig = BedrockHostConfiguration.Read(Environment.GetEnvironmentVariable);
            startupStage = "engineering";
            var engineeringFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_ENGINEERING_FILE");
            var sourceProfile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORK_SOURCES");
            var localDiagnostics = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_DIAGNOSTICS");
            var nativeEngineering = LocalPersonalEngineering.Read(personalIdentity is not null, localDiagnostics,
                Environment.GetEnvironmentVariable, operationConfiguration, projectsMode, profilePolicyPath is not null, engineeringFile);
            var managedPersonal = nativeEngineering is { Managed: true };
            var personalPreSubmit = nativeEngineering is { PreSubmit: true };
            if (managedPersonal && (personalIdentity is not { AccountBacked: true } || rehearsalDatabase ||
                operationConfiguration.Deployment != personalIdentity.Principal))
                throw new InvalidOperationException("Managed personal engineering requires the production database and its enrolled local owner.");
            startupStage = "engineering-profile-inventory";
            var profilePolicies = profilePolicyPath is null ? null :
                EngineeringProfilePolicies.LoadForInstallation(profilePolicyPath, profilePolicyPin!, personalPreSubmit, managedPersonal);
            startupStage = "engineering";
            var nativeRehearsalSetup = rehearsalTls && personalIdentity is not null && nativeEngineering is null &&
                localDiagnostics is null && projectsMode == "personal-and-shared" && !operationConfiguration.AdmissionEnabled &&
                !operationConfiguration.DispatchEnabled && !operationConfiguration.PublicationEnabled && sourceProfile is null;
            if (rehearsalDatabase && engineeringFile is null && !nativeRehearsalSetup)
                throw new InvalidOperationException("Test storage requires an explicit engineering profile.");
            if (engineeringFile is not null && (!workspaceEnabled || !databaseEnabled || workflowComposition is not null))
                throw new InvalidOperationException("The engineering profile requires a durable workspace and a single trusted catalog.");
            var generationFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_ENGINEERING_GENERATIONS_FILE");
            var generationPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_ENGINEERING_GENERATIONS_SHA256");
            if ((generationFile is null) != (generationPin is null) || generationFile != null &&
                (engineeringFile == null || operationConfiguration.Deployment == null || scheduling is not IEngineeringGenerationStore))
                throw new InvalidOperationException("Engineering generation selection requires deployment-owned inventory, pin and durable storage.");
            EngineeringGenerations? generations = null;
            var publicationFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_GITHUB_PUBLICATION_FILE");
            var publicationPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_GITHUB_PUBLICATION_SHA256");
            if ((publicationFile is null) != (publicationPin is null) || publicationFile != null &&
                (engineeringFile == null || rehearsalPublisher != null))
                throw new InvalidOperationException("Stock publication requires a pinned deployment selection and a production engineering catalog.");
            var localProviderEpochPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_PROVIDER_EPOCH_FILE");
            var localProviderEpochPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_PROVIDER_EPOCH_SHA256");
            if ((localProviderEpochPath is null) != (localProviderEpochPin is null) ||
                localProviderEpochPath is not null && (!(managedPersonal || personalCatalogueRehearsal) || epoch is not null))
                throw new InvalidOperationException("The personal receiver credential epoch requires the exact managed profile and pin.");
            var personalCatalogue = Confluxor.Worker.Inference.PersonalCatalogueSelection.ReadLaunch(
                Environment.GetEnvironmentVariable, managedPersonal ? personalIdentity?.Principal :
                    personalCatalogueRehearsal ? operationConfiguration.Deployment : null) is { } launched
                ? launched with { LocalRecoveryOnly = !operationConfiguration.AdmissionEnabled && !operationConfiguration.DispatchEnabled }
                : null;
            Func<PersonalOutputAdmission?>? currentOutputPolicy = null;
            var quarantineFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_QUALIFICATION_QUARANTINE_FILE");
            var quarantinePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_QUALIFICATION_QUARANTINE_SHA256");
            var additionalQuarantineFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE_FILE");
            var additionalQuarantinePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_ADDITIONAL_QUALIFICATION_QUARANTINE_SHA256");
            var thirdQuarantineFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_THIRD_QUALIFICATION_QUARANTINE_FILE");
            var thirdQuarantinePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_THIRD_QUALIFICATION_QUARANTINE_SHA256");
            var fourthQuarantineFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_FOURTH_QUALIFICATION_QUARANTINE_FILE");
            var fourthQuarantinePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_FOURTH_QUALIFICATION_QUARANTINE_SHA256");
            var fifthQuarantineFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_FIFTH_QUALIFICATION_QUARANTINE_FILE");
            var fifthQuarantinePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_FIFTH_QUALIFICATION_QUARANTINE_SHA256");
            if ((fifthQuarantineFile is null) != (fifthQuarantinePin is null) ||
                fifthQuarantineFile is not null && fourthQuarantineFile is null ||
                (fourthQuarantineFile is null) != (fourthQuarantinePin is null) ||
                fourthQuarantineFile is not null && thirdQuarantineFile is null ||
                (thirdQuarantineFile is null) != (thirdQuarantinePin is null) ||
                thirdQuarantineFile is not null && additionalQuarantineFile is null ||
                (additionalQuarantineFile is null) != (additionalQuarantinePin is null) ||
                additionalQuarantineFile is not null && quarantineFile is null ||
                (quarantineFile is null) != (quarantinePin is null) ||
                quarantineFile is not null && (!OperatingSystem.IsMacOS() ||
                    !(managedPersonal && personalIdentity is { AccountBacked: true } || personalCatalogueRehearsal) ||
                    personalCatalogue is null || scheduling is not PostgreSqlOrchestrationPersistence))
                throw new InvalidOperationException("Qualification quarantine requires a selected personal catalogue installation.");
            var providerEpoch = localProviderEpochPath is null ? epoch :
                CredentialEpochFence.LoadProviderOnly(localProviderEpochPath, localProviderEpochPin!, personalCatalogue);
            var providerManifest = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_PROVIDER_CREDENTIAL_VERSIONS");
            var providerCustody = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_PROVIDER_CREDENTIAL_DIRECTORY");
            if ((providerManifest != null || providerCustody != null || providerEpoch?.Selects("provider") == true) &&
                (providerManifest == null || providerCustody == null || providerEpoch?.Selects("provider") != true || engineeringFile == null))
                throw new InvalidOperationException("Provider credential versions require a selected provider epoch, private custody and engineering catalog.");
            if (personalPreSubmit && (personalCatalogue is null || providerEpoch?.PersonalEnrollment is null ||
                publicationFile is null || publicationPin is null))
                throw new InvalidOperationException("Personal pre-submit requires the enrolled catalogue receiver and pinned publisher.");
            var providerCredentials = providerManifest is null ? null :
                new Confluxor.Worker.Inference.ProviderEpochCredentials(providerEpoch!,providerManifest,providerCustody!);
            engineeringProviders = engineeringFile is null ? null : new ProviderRegistry();
            var workflow = workflowComposition?.Invoke(scheduling!);
            StockEngineeringCatalog? catalog = null;
            var qualificationEvidence = PinnedProviderEvidence.Configured("CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS");
            var catalogueEvidence = PinnedProviderEvidence.Configured("CONFLUXOR_MANAGEMENT_MODEL_CATALOGUE");
            if ((qualificationEvidence != null || catalogueEvidence != null) &&
                (engineeringFile == null || operationConfiguration.Deployment == null))
                throw new InvalidOperationException("Provider model evidence requires an installed engineering catalog and deployment identity.");

            if (rehearsalPublisher is not null && (!rehearsalDatabase || engineeringFile is null))
                throw new InvalidOperationException("A synthetic publisher requires the explicit rehearsal database and catalog.");
            if (engineeringFile is not null)
            {
                var retainExpiredGatewayMetadata = profilePolicies?.MaximumBuildProviderExecutionSeconds() > 0;
                if (generationFile != null)
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    generations = await EngineeringGenerations.Load(generationFile,generationPin!,operationConfiguration.Deployment!.Value,engineeringFile,
                        scheduling!, (IEngineeringGenerationStore)scheduling!, rehearsalDatabase,
                        Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"),providerCredentials,
                        providerEpoch is null ? null : providerEpoch.Current,deadline.Token,rehearsalPublisher != null,
                        gatewayTrustKeyDigest: nativeEngineering?.GatewayTrustKeyDigest,
                        personalInstallation: managedPersonal || personalCatalogueRehearsal,
                        personalCatalogue: personalCatalogue, personalPreSubmit: personalPreSubmit,
                        retainExpiredGatewayMetadata: retainExpiredGatewayMetadata);
                }
                catalog = generations?.Running ?? StockEngineeringCatalog.LoadForInstallation(engineeringFile, scheduling!, TimeProvider.System,
                    Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"),
                    credentialEpoch: providerEpoch is null ? null : providerEpoch.Current, expectedRevision: nativeEngineering?.CatalogDigest,
                    gatewayTrustKeyDigest: nativeEngineering?.GatewayTrustKeyDigest,
                    personalInstallation: managedPersonal || personalCatalogueRehearsal,
                    personalCatalogue: personalCatalogue, personalPreSubmit: personalPreSubmit,
                    retainExpiredGatewayMetadata: retainExpiredGatewayMetadata);
                if (rehearsalDatabase && personalCatalogueRehearsal)
                    catalog.EnableIsolatedPersonalSourceFixture();
                else if (rehearsalDatabase && catalog.SupportsQualifiedSourceFixture && catalog.AllowsSyntheticPublisher)
                {
                    catalog.EnableQualifiedSourceFixture();
                }
                if (managedPersonal && providerCredentials is null &&
                    (generations?.Catalogs.Values ?? [catalog]).Any(entry => entry.HasQualifiedGateway))
                    throw new InvalidOperationException("Personal qualified inference requires mounted receiver credentials with no ambient fallback.");
                if (catalog.IsOfflineRehearsal && !rehearsalDatabase)
                    throw new InvalidOperationException("The catalog must use its intended database environment.");
                if (quarantineFile is not null)
                {
                    var quarantineOwner = managedPersonal ? personalIdentity!.Principal : operationConfiguration.Deployment!.Value;
                    var plan = PersonalQualificationQuarantineSelection.Read(quarantineFile, quarantinePin!, quarantineOwner);
                    if (plan.Workspace != catalog.Workspace ||
                        catalog.CredentialRoute(plan.Provider) is not { InstallationCatalogueQualification: true, UsesPersonalSubscription: true })
                        throw new InvalidOperationException("Qualification quarantine does not match the installed subscription route.");
                    var additionalPlan = additionalQuarantineFile is null ? null : PersonalQualificationQuarantineSelection.Read(
                        additionalQuarantineFile, additionalQuarantinePin!, quarantineOwner, additional: true);
                    if (additionalPlan is not null && (additionalPlan.Workspace != plan.Workspace || additionalPlan.Provider != plan.Provider ||
                        additionalPlan.Operation == plan.Operation || additionalPlan.Dispatch == plan.Dispatch))
                        throw new InvalidOperationException("The additional quarantine must bind a distinct operation on the same installed route.");
                    var thirdPlan = thirdQuarantineFile is null ? null : PersonalQualificationQuarantineSelection.Read(
                        thirdQuarantineFile, thirdQuarantinePin!, quarantineOwner, third: true);
                    if (thirdPlan is not null && (thirdPlan.Workspace != plan.Workspace || thirdPlan.Provider != plan.Provider ||
                        thirdPlan.Operation == plan.Operation || thirdPlan.Dispatch == plan.Dispatch ||
                        thirdPlan.Operation == additionalPlan?.Operation || thirdPlan.Dispatch == additionalPlan?.Dispatch))
                        throw new InvalidOperationException("The third quarantine must bind a distinct operation on the same installed route.");
                    var fourthPlan = fourthQuarantineFile is null ? null : PersonalQualificationQuarantineSelection.Read(
                        fourthQuarantineFile, fourthQuarantinePin!, quarantineOwner, fourth: true);
                    if (fourthPlan is not null && (fourthPlan.Workspace != plan.Workspace || fourthPlan.Provider != plan.Provider ||
                        new[] { plan, additionalPlan, thirdPlan }.Any(earlier =>
                            earlier?.Operation == fourthPlan.Operation || earlier?.Dispatch == fourthPlan.Dispatch)))
                        throw new InvalidOperationException("The fourth quarantine must bind a distinct operation on the same installed route.");
                    var fifthPlan = fifthQuarantineFile is null ? null : PersonalQualificationQuarantineSelection.Read(
                        fifthQuarantineFile, fifthQuarantinePin!, quarantineOwner, fifth: true);
                    if (fifthPlan is not null && (fifthPlan.Workspace != plan.Workspace || fifthPlan.Provider != plan.Provider ||
                        new[] { plan, additionalPlan, thirdPlan, fourthPlan }.Any(earlier =>
                            earlier?.Operation == fifthPlan.Operation || earlier?.Dispatch == fifthPlan.Dispatch)))
                        throw new InvalidOperationException("The fifth quarantine must bind a distinct operation on the same installed route.");
                    var personalScheduling = (PostgreSqlOrchestrationPersistence)scheduling!;
                    var outputPolicyFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_OUTPUT_FILE");
                    var outputPolicyPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_OUTPUT_SHA256");
                    if (outputPolicyFile is not null || outputPolicyPin is not null)
                    {
                        if (outputPolicyFile is null || outputPolicyPin is null ||
                            !EngineeringGenerations.FileMatches(outputPolicyFile, outputPolicyPin, PersonalOutputAdmission.MaximumDocumentBytes))
                            throw new InvalidOperationException("The personal output admission policy must be pinned.");
                        var policy = System.Text.Json.JsonSerializer.Deserialize<PersonalOutputAdmission>(
                            Inference.ChatGptOAuthTransport.ReadPinned(outputPolicyFile, outputPolicyPin, PersonalOutputAdmission.MaximumDocumentBytes),
                            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
                            {
                                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
                                AllowDuplicateProperties = false
                            });
                        if (policy is not { Valid: true } || policy.Owner != plan.Owner || policy.Workspace != plan.Workspace ||
                            policy.Provider != plan.Provider)
                            throw new InvalidOperationException("The personal output policy does not match the selected qualification.");
                        currentOutputPolicy = () =>
                            (personalCatalogueRehearsal || personalIdentity!.Current()) &&
                            EngineeringGenerations.FileMatches(outputPolicyFile, outputPolicyPin,
                                PersonalOutputAdmission.MaximumDocumentBytes) ? policy : null;
                        personalScheduling.ReadPersonalOutputPolicy = currentOutputPolicy;
                    }
                    personalScheduling.QualificationQuarantine = plan;
                    personalScheduling.AdditionalQualificationQuarantine = additionalPlan;
                    personalScheduling.ThirdQualificationQuarantine = thirdPlan;
                    personalScheduling.FourthQualificationQuarantine = fourthPlan;
                    personalScheduling.FifthQualificationQuarantine = fifthPlan;
                    personalScheduling.QualificationQuarantineCurrent = () =>
                        EngineeringGenerations.FileMatches(quarantineFile, quarantinePin!, 4096) &&
                        (additionalQuarantineFile is null || EngineeringGenerations.FileMatches(additionalQuarantineFile, additionalQuarantinePin!, 4096)) &&
                        (thirdQuarantineFile is null || EngineeringGenerations.FileMatches(thirdQuarantineFile, thirdQuarantinePin!, 4096)) &&
                        (fourthQuarantineFile is null || EngineeringGenerations.FileMatches(fourthQuarantineFile, fourthQuarantinePin!, 4096)) &&
                        (fifthQuarantineFile is null || EngineeringGenerations.FileMatches(fifthQuarantineFile, fifthQuarantinePin!, 4096));
                }
                if (rehearsalTls && !catalog.IsDeterministicRehearsal ||
                    nativeEngineering is not null && catalog.IsOfflineRehearsal != rehearsalTls)
                    throw new InvalidOperationException("Native rehearsal requires the TLS test database and a deterministic-only catalog.");
                foreach (var reason in catalog.UnavailableReasons)
                    Console.Error.WriteLine("Engineering admission unavailable: " + reason);
                if (qualificationEvidence != null)
                {
                    if (!catalog.HasQualifiedGateway)
                        throw new InvalidOperationException("Independent model qualifications require a registered qualified gateway.");
                    var modelQualifications = new ProviderModelQualifications(qualificationEvidence, operationConfiguration.Deployment!.Value);
                    foreach (var candidate in generations?.Catalogs.Values ?? [catalog])
                        candidate.RequireModelQualifications(modelQualifications);
                }
                var artifacts = new FileEngineeringCandidateStore(catalog.OutputDirectory, catalog.Workspace);
                catalog.Register(engineeringProviders!, providerCredentials, artifacts, scheduling as ISubscriptionInputLimitConfiguration,
                    operationConfiguration.Deployment ?? Guid.Empty);
                if (bedrockHostConfig is not null)
                {
                    var configuredBedrockRoute = engineeringProviders?.ListRegistered()
                        .Select(r => catalog.CredentialRoute(r.Capabilities.ProviderId))
                        .FirstOrDefault(r => r?.Evidence.Native?.Protocol == Confluxor.Worker.Inference.NativeInferenceRoute.Converse);
                    bedrockHostConfig.ValidateAgainstGateway(configuredBedrockRoute);
                }
                var draftArtifacts = new StockDraftArtifacts(catalog, artifacts);
                if (rehearsalPublisher is not null && !catalog.AllowsSyntheticPublisher)
                    throw new InvalidOperationException("A synthetic publisher requires offline or loopback-only inference.");
                var publisher = publicationFile is null ? rehearsalPublisher?.Invoke() :
                    StockDraftPublication.Create(publicationFile, publicationPin!, catalog, draftArtifacts, epoch is null ? null : epoch.Current, rehearsalDatabase);
                publisherLifetime = publisher as IDisposable;
                workflow = new EngineeringWorkflowService(scheduling!, (IOrchestrationPersistence)scheduling!,
                    engineeringProviders!, catalog, catalog, TimeProvider.System,
                    backend: catalog.Verifier, publisher: personalPreSubmit ? null : publisher, controls: catalog.Controls, gitReviews: draftArtifacts, outputs: artifacts,
                    generatedCandidates: draftArtifacts, executableCheck: catalog.ExecutableCheck);
            }
            if (workflow is not null && profilePolicies is not null)
            {
                using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if (scheduling is not IEngineeringRunIntentStore intents || !await intents.EngineeringRunIntentsAvailableAsync(probe.Token))
                    throw new InvalidOperationException("Project run intents require their append-only runtime schema.");
            }
            var localSourcePolicies = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_SOURCE_POLICY_DIR");
            var localSourceArtifacts = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_SOURCE_ARTIFACT_DIR");
            var remoteSourcePolicies = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_REMOTE_SOURCE_POLICY_DIR");
            var custodyReserve = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_SOURCE_CUSTODY_MIN_FREE_BYTES");
            var sourcePolicies = remoteSourcePolicies ?? localSourcePolicies;
            LocalDirectorySourceCapture? localSource = null;
            if (sourcePolicies is not null || localSourceArtifacts is not null || custodyReserve is not null)
            {
                if (sourcePolicies is null || localSourceArtifacts is null || workflow is null || profilePolicies is null ||
                    localSourcePolicies is not null && localSourcePolicies != sourcePolicies ||
                    scheduling is not IEngineeringRunSourceStore sources)
                    throw new InvalidOperationException("Engineering source capture requires shared protected directories and project intent intake.");
                long? minimumFreeBytes = null;
                if (custodyReserve is not null)
                {
                    if (!long.TryParse(custodyReserve, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) || bytes <= 0)
                        throw new InvalidOperationException("The source custody free-space reserve must be a positive byte count.");
                    minimumFreeBytes = bytes;
                }
                using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if (!await sources.EngineeringSourceBaselinesAvailableAsync(probe.Token))
                    throw new InvalidOperationException("Local source capture requires the append-only baseline schema.");
                localSource = new(sourcePolicies, localSourceArtifacts, minimumFreeBytes);
                workflow?.ConfigureSourceEquivalence(localSource);
            }
            startupStage = "engineering-build-policy";
            var localBuildFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE");
            var localBuildPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256");
            if (nativeEngineering is { AllowLocalApply: true } && (localBuildFile is null || localSourcePolicies is null))
                throw new InvalidOperationException("Native guarded apply requires approved local source and Build policies.");
            if (personalPreSubmit && (catalog?.RemoteDraftsEnabled != true || localSource is null))
                throw new InvalidOperationException("Personal pre-submit requires the remote source and remote-only publisher policies.");
            if (!personalPreSubmit && catalog?.RemoteDraftsEnabled == true && (localBuildFile is null || remoteSourcePolicies is null))
                throw new InvalidOperationException("Remote Build draft publication requires an approved remote Build configuration.");
            IEngineeringExecutionRecovery? localBuildRecovery = null;
            if (localBuildFile is not null || localBuildPin is not null)
            {
                if (localBuildFile is null || localBuildPin is null || catalog is null || localSource is null ||
                    profilePolicies is null || engineeringProviders is null ||
                    scheduling is not (IEngineeringRunSourceStore and IEngineeringSchedulingReads))
                    throw new InvalidOperationException("A local Build requires approved stock source and execution settings.");
                if (remoteSourcePolicies is not null)
                {
                    using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    if (scheduling is not IRemoteBuildVerification verification ||
                        !await verification.RemoteBuildVerificationAvailableAsync(probe.Token))
                        throw new InvalidOperationException("Remote Build requires durable verification recovery storage.");
                }
                localBuildRecovery = catalog.ConfigureLocalBuild(localBuildFile, localBuildPin, localSource,
                    (IEngineeringRunSourceStore)scheduling, (IEngineeringSchedulingReads)scheduling, profilePolicies,
                    engineeringProviders, allowLocal: localSourcePolicies is not null, allowRemote: remoteSourcePolicies is not null,
                    personalProfileDirectory: nativeEngineering is null && !personalCatalogueRehearsal ? null : localIdentityDirectory);
            }
            var provisioningFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_PROVISIONING_FILE");
            var provisioningPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_PROVISIONING_SHA256");
            if (provisioningFile is not null || provisioningPin is not null ||
                nativeEngineering is not null && (operationConfiguration.AdmissionEnabled || operationConfiguration.DispatchEnabled))
            {
                startupStage = "personal-execution-provisioning";
                if (OperatingSystem.IsWindows() || nativeEngineering is null ||
                    personalIdentity is not { AccountBacked: true } account || catalog is null || engineeringProviders is null ||
                    operationConfiguration.Deployment is not { } installation ||
                    provisioningFile is null || provisioningPin is null ||
                    scheduling is not PostgreSqlOrchestrationPersistence personalStore)
                    throw new InvalidOperationException("Personal execution requires approved provisioning before effects can open.");
                var plan = LocalExecutionProvisioning.Read(provisioningFile, provisioningPin, installation, account.Principal,
                    catalog, engineeringProviders, rehearsalTls, currentOutputPolicy?.Invoke());
                bool CurrentProvisioning() => account.Current() &&
                    EngineeringGenerations.FileMatches(provisioningFile, provisioningPin, LocalExecutionProvisioning.MaximumBytes);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var result = await personalStore.ProvisionPersonalExecutionAsync(plan, CurrentProvisioning, deadline.Token);
                if (result is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied))
                    throw new InvalidOperationException("Personal execution provisioning is unauthorized or conflicts with existing policy.");
            }
            var computeFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_FILE");
            var computePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_SHA256");
            if (computeFile is not null || computePin is not null ||
                personalIdentity is null && rehearsalTls && catalog is not null && operationConfiguration.DispatchEnabled)
            {
                startupStage = "managed-execution-provisioning";
                if (OperatingSystem.IsWindows() || personalIdentity is not null || identityPath is null || identity is null ||
                    catalog is null || engineeringProviders is null || operationConfiguration.Deployment is not { } installation ||
                    computeFile is null || computePin is null || scheduling is not PostgreSqlOrchestrationPersistence managedStore)
                    throw new InvalidOperationException("Managed execution requires an approved compute plan, managed identity and durable workspace storage.");
                var plan = LocalExecutionProvisioning.ReadManaged(computeFile, computePin, installation, catalog, engineeringProviders, rehearsalTls);
                bool CurrentCompute() => identity.IsVerifiedUser(plan.Administrator) &&
                    EngineeringGenerations.FileMatches(computeFile, computePin, LocalExecutionProvisioning.MaximumBytes);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var result = await managedStore.ProvisionManagedExecutionAsync(plan, CurrentCompute, deadline.Token);
                if (result is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied))
                    throw new InvalidOperationException("Managed compute provisioning is unauthorized or conflicts with existing capacity.");
            }
            var reportingPath = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_REPORTING_FILE");
            var reporting = reportingPath is null ? null : workspaceEnabled && scheduling is Confluxor.Core.Observability.IReportingEvidenceStore evidence &&
                scheduling is Confluxor.Core.Persistence.IOrchestrationPersistence receipts
                ? new OutcomeReportingService(scheduling, evidence, receipts, ReportingConfiguration.Load(reportingPath), workflow)
                : throw new InvalidOperationException("Reporting requires workspace management and durable reporting storage.");
            if (workflow is not null) operationConfiguration.Apply(workflow.Controls);
            if ((sourceProfile is not null || workSources is not null) && !workspaceEnabled ||
                (sourceProfile is not null && workSources is not null))
                throw new InvalidOperationException("Work sources require workspace management and one configuration source.");
            var fixtureFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_FILE");
            var fixturePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_SHA256");
            WorkSourceLoopbackFixture? sourceFixture = null;
            if (fixtureFile is not null || fixturePin is not null)
            {
                if (OperatingSystem.IsWindows() || fixtureFile is null || fixturePin is null || sourceProfile is null ||
                    !rehearsalDatabase || catalog?.AllowsLoopbackSourceFixture != true)
                    throw new InvalidOperationException("GitHub work-source fixture requires pinned disposable offline rehearsal.");
                sourceFixture = new(fixtureFile, fixturePin);
            }
            using var fixtureLifetime = sourceFixture;
            using var sourceHttp = sourceProfile is null ? null : sourceFixture is null
                ? WorkSourceConfiguration.CreateClient() : WorkSourceConfiguration.CreateFixtureClient(sourceFixture);
            var clock = TimeProvider.System;
            var workSourceCredentials = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WORK_SOURCE_CREDENTIAL_DIRECTORY");
            if (managedPersonal && sourceProfile is not null && workSourceCredentials is null ||
                workSourceCredentials is not null && (!managedPersonal || sourceProfile is null ||
                    !PostgreSqlMountedCredential.ValidDirectory(workSourceCredentials)))
                throw new InvalidOperationException("Mounted issue-source credentials require the managed personal profile.");
            if (sourceProfile is not null)
                workSources = WorkSourceConfiguration.Load(sourceProfile, sourceHttp!,
                    workSourceCredentials is null ? Environment.GetEnvironmentVariable :
                        name => PostgreSqlMountedCredential.Read(workSourceCredentials, name.ToLowerInvariant()),
                    clock, githubFixture: sourceFixture is not null);
            if (workSources is not null && (scheduling is not IWorkSourceDecisionStore || scheduling is not IWorkSourceInvocationStorage))
                throw new InvalidOperationException("Management work sources require durable invocation authority.");
            Func<bool>? currentSourceAuthority = epoch is null && sourceFixture is null ? null :
                () => epoch?.Current() != false && sourceFixture?.Current() != false;
            var backlog = workSources is null ? null : new WorkSourceBacklog(scheduling!, workSources, clock)
            {
                CredentialEpoch = currentSourceAuthority,
                HoldCredentialEpoch = epoch is null ? null : epoch.HoldActiveEpoch,
                RequireInvocationAuthority = true
            };
            var githubTriggerFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_GITHUB_TRIGGER_FILE");
            var githubTriggerPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_GITHUB_TRIGGER_SHA256");
            GitHubIssueLabelTrigger? githubTrigger = null;
            if (githubTriggerFile is not null || githubTriggerPin is not null)
            {
                if (OperatingSystem.IsWindows() || githubTriggerFile is null || githubTriggerPin is null ||
                    identity is null || backlog is null || !workspaceEnabled || projectsMode is null || profilePolicies is null ||
                    catalog is null || workflow is null || localSource is null || remoteSourcePolicies is null || localBuildFile is null ||
                    scheduling is not IEngineeringRunSourceStore)
                    throw new InvalidOperationException("GitHub issue triggers require pinned remote Build and durable work sources.");
                githubTrigger = new(githubTriggerFile, githubTriggerPin);
            }
            if (database!=null && scheduling is not IClarificationDecisionStore)
                throw new InvalidOperationException("Installed clarification requires durable effect-time decisions.");
            var questions = scheduling is null ? null : new ClarificationApi(scheduling, workspaceEnabled,
                epoch is null ? null : epoch.Current, requireDurableAuthority: true);
            var port = ReadInteger("PORT", 8443, 1024, 65535);
            if (teamPortal is not null && new Uri(teamPortal.RedirectUri) !=
                new Uri($"https://127.0.0.1:{port}/team/callback"))
                throw new InvalidOperationException("The portal callback must match the configured management listener.");
            startupStage = "console";
            var consoleAssets = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CONSOLE_ASSETS");
            var consoleRegistration = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CONSOLE_REGISTRATION");
            var ownerRegistration = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CONSOLE_OWNER_REGISTRATION");
            var consolePublicOrigin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CONSOLE_PUBLIC_ORIGIN");
            if (portalProfile != "disabled" && (consoleAssets is null && (consoleRegistration is not null || consolePublicOrigin is not null || ownerRegistration is not null) ||
                consoleRegistration is not null && !workspaceEnabled))
                throw new InvalidOperationException("The console requires an enabled portal, assets and workspace management for a tenant registration.");
            var consolePortal = portalProfile == "disabled" || consoleAssets is null ? null :
                new ConsolePortal(consoleAssets, consoleRegistration, $"https://127.0.0.1:{port}", consolePublicOrigin, ownerRegistration, identity?.Owner);
            var capacity = ReadInteger("CAPACITY", 256, 1, 4096);
            var interval = ReadInteger("POLL_MS", 1000, 250, 10000);
            var minimumTls = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_MIN_TLS") ?? "1.2";
            var protocols = minimumTls switch
            {
                "1.2" => SslProtocols.Tls12 | SslProtocols.Tls13,
                "1.3" => SslProtocols.Tls13,
                _ => throw new InvalidOperationException("Invalid management TLS policy.")
            };
            var engineeringFault = 0;
            startupStage = "queue-state";
            var stateDirectory = AbsolutePath("STATE_DIR");
            using var queue = QueueState.OpenHosted(stateDirectory, capacity, epoch);
            var directListener = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_DIRECT_LISTENER") switch
            {
                null or "enabled" => true,
                "disabled" => false,
                _ => throw new InvalidOperationException("Invalid direct listener selection.")
            };
            var ingressPort = ReadInteger("INGRESS_PORT", 0, 1024, 65535);
            if (ingressPort == port || !directListener && ingressPort == 0)
                throw new InvalidOperationException("Management requires distinct enabled listener ports.");
            var localEngineering = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_DIRECT_LOCAL_ENGINEERING") switch
            {
                null or "enabled" => directListener && ingressPort == 0 && consolePublicOrigin is null,
                "disabled" => false,
                _ => throw new InvalidOperationException("Invalid local engineering listener policy.")
            };
            if (localSourcePolicies is not null && !localEngineering)
                throw new InvalidOperationException("Local source capture requires private direct loopback management without forwarding.");
            if (localBuildRecovery is not null)
            {
                startupStage = "engineering-build-recovery";
                Console.Error.WriteLine("Reconciling the configured Build verifier before HTTPS startup.");
                using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                if (!await localBuildRecovery.ReconcileExecutionAsync(probe.Token))
                    throw new InvalidOperationException("The isolated local Build backend could not reconcile.");
            }
            startupStage = "listener-credential";
            using var listenerLease = epoch?.HoldManagementListener(port, minimumTls, directListener, ingressPort);
            using var certificate = LoadEpochListener(epoch);
            if (epoch?.Selects("management-tls") == true)
                epoch.RequireArtifact("management-tls", certificate.RawData);
            if (personalIdentity is not null && (!workspaceEnabled ||
                (databaseProfile != "portable" && !(rehearsalTls && (nativeEngineering is not null || nativeRehearsalSetup))) || !localEngineering ||
                scheduling is not (IOwnerBootstrapFenceStore and IGovernanceDecisionJournal)))
                throw new InvalidOperationException("Native personal identity requires the private loopback workspace listener and durable owner evidence.");
            var ingressEpoch = epoch?.Selects("ingress-trust") == true ? epoch : null;
            if (ingressEpoch != null && ingressPort == 0)
                throw new InvalidOperationException("The selected ingress trust epoch requires its authenticated listener.");
            if (ingressPort == 0 && Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INGRESS_VERSIONS") != null)
                throw new InvalidOperationException("An ingress version mount requires the forwarding listener.");
            using var ingress = ingressPort == 0 ? null : EpochArtifactMount.OpenIngress(ingressPort,stateDirectory,ingressEpoch);
            var api = new ManagementApi(queue, access, operationConfiguration.AdmissionEnabled)
            {
                Deployment = operationConfiguration.Deployment,
                PolicyDigest = operationConfiguration.PolicyDigest(),
                Epoch = epoch
            };
            var telemetry = CreateTelemetry(queue, access);

            startupStage = "observability";
            var observabilityFile = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_OBSERVABILITY_FILE");
            var telemetryInventory = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_TELEMETRY_PROFILES_FILE");
            var telemetryPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_TELEMETRY_PROFILES_SHA256");
            TelemetryProfiles? telemetryProfiles = null;
            RuntimeTelemetryConfiguration? telemetryProfile = null;
            Func<bool>? currentObservability = null;
            if ((telemetryInventory is null) != (telemetryPin is null))
                throw new InvalidOperationException("Managed telemetry requires an inventory and its approved digest.");
            if (telemetryInventory != null)
            {
                if (observabilityFile == null || operationConfiguration.Deployment is not { } telemetryDeployment ||
                    scheduling is not ITelemetryProfileStore approvals)
                    throw new InvalidOperationException("Managed telemetry requires its default profile, deployment and durable selector.");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                telemetryProfiles = await TelemetryProfiles.LoadAsync(telemetryInventory, telemetryPin!, telemetryDeployment,
                    observabilityFile, approvals, deadline.Token);
                telemetryProfile = telemetryProfiles.Running;
                currentObservability = telemetryProfiles.Current;
            }
            else if (observabilityFile != null)
                telemetryProfile = RuntimeTelemetryConfiguration.Load(observabilityFile, out currentObservability);
            var workerCount = engineeringFile is null ? 0 : ReadInteger("ENGINEERING_WORKERS", 1, 1, 32);
            var runtimeTelemetry = telemetryProfile is null ? null : new RuntimeTelemetry(
                telemetryProfile, AbsolutePath("STATE_DIR"), workerCount,
                database, scheduling as IOperationalEventDeliveryStore, () => engineeringProviders?.ListRegistered()
                    .Select(r => catalog!.ObserveQualification(r.Capabilities.ProviderId)).ToArray() ?? [],
                currentExport: () => currentObservability!() && epoch?.Current() != false,
                holdExportEpoch: epoch is null ? null : epoch.HoldActiveEpoch)
                { ManagementReadiness = () => queue.Ready };

            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
            if (windowsService)
                builder.Services.AddWindowsService(options => options.ServiceName = "ConfluxorManagement");
            else
                builder.Host.UseConsoleLifetime();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel().PreferHostingUrls(false);
            builder.Services.AddRouting();
            if (identity is not null)
                builder.Services.AddSingleton(new SelfIdentityDisclosure(scheduling as IGovernanceDecisionJournal,
                    journalRequired: scheduling is not null || operationConfiguration.Deployment is not null,
                    operationConfiguration.Deployment, epoch is null ? null : epoch.Current));
            builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(15));
            if (epoch is not null)
                builder.Services.AddHostedService(services => PostgreSqlRuntimeEpoch.Monitor(epoch,
                    services.GetRequiredService<IHostApplicationLifetime>(), database));
            if (scheduling is PostgreSqlOrchestrationPersistence fundedStorage)
                builder.Services.AddHostedService(_ => new FundingWaiterMaintenance(fundedStorage));
            if (runtimeTelemetry is not null) builder.Services.AddHostedService(_ => runtimeTelemetry);
            else if (scheduling is IOperationalEventDeliveryStore maintenance)
                builder.Services.AddHostedService(_ => new EvidenceRetention(maintenance));
            if (identity?.Owner is not null && scheduling is PostgreSqlOrchestrationPersistence guardrails)
                builder.Services.AddHostedService(_ => new GuardrailRestoration(guardrails));
            builder.Services.AddHostedService<ManagementPump>(_ => new ManagementPump(queue, TimeSpan.FromMilliseconds(interval), telemetry, operationConfiguration.DispatchEnabled));
            if (engineeringFile is not null && workflow is not null)
                builder.Services.AddHostedService<EngineeringPump>(services => new(workflow, TimeSpan.FromMilliseconds(interval), workerCount, runtimeTelemetry)
                {
                    StopHost = () =>
                    {
                        if (Interlocked.Exchange(ref engineeringFault, 1) == 0)
                            services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
                    }
                });
            builder.WebHost.ConfigureKestrel(options =>
            {
                // Use the explicit listener exclusively, including when hosting configuration is present.
                options.Configure(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), reloadOnChange: false);
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = 0;
                options.Limits.MaxRequestHeadersTotalSize = 8192;
                options.Limits.MaxConcurrentConnections = 32;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
                options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
                if (directListener) options.Listen(IPAddress.Loopback, port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http1;
                    listen.UseHttps(https =>
                    {
                        https.ServerCertificate = certificate;
                        https.SslProtocols = protocols;
                        if (identity is not null || epoch is not null)
                            https.OnAuthenticate = (_, ssl) =>
                            {
                                if (epoch?.Current() == false) throw new AuthenticationException("The TLS credential epoch was fenced.");
                                ssl.AllowTlsResume = false;
                            };
                    });
                });
                if (ingress is not null) options.Listen(IPAddress.Loopback, ingress.Port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http1;
                    listen.UseHttps(https => ingress.Configure(https, certificate, epoch));
                });
            });

            await using var app = builder.Build();
            using var requestEffects = new CancellationTokenSource();
            app.Lifetime.ApplicationStarted.Register(queue.Start);
            using var stopping = app.Lifetime.ApplicationStopping.Register(() =>
            {
                shutdownBudget.CancelAfter(TimeSpan.FromSeconds(15));
                queue.Stop();
                workflow?.Controls.StopAll();
                requestEffects.CancelAfter(EngineeringPump.DrainWindow);
            });
            app.Use(async (context, next) =>
            {
                if (epoch is not null) context.Features.Set(epoch);
                if (epoch?.Current() == false)
                {
                    context.Response.StatusCode = 503;
                    return;
                }
                if (!string.Equals(context.Request.Host.Host, "127.0.0.1", StringComparison.Ordinal) ||
                    context.Request.Host.Port != port || !context.Request.IsHttps)
                {
                    context.Response.StatusCode = 400;
                    return;
                }
                if (context.Connection.LocalPort == ingress?.Port ? !ingress.Admit(context) : HybridIngress.HasHeaders(context))
                {
                    context.Response.StatusCode = 403;
                    return;
                }

                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["Content-Security-Policy"] = teamPortal is not null &&
                    context.Request.Path.StartsWithSegments("/team")
                    ? TeamPortal.ContentSecurityPolicy(teamPortal)
                    : "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (scheduling is IOperationalSecurityStore audit)
                {
                    context.Response.OnStarting(() => ManagementGovernanceHttp.RecordRefusalAsync(
                        context, audit, identity, Transport(context), app.Lifetime.ApplicationStopping));
                }
                await next(context);
                runtimeTelemetry?.ObserveAccess(context.Response.StatusCode);
            });

            if (consolePortal is null && (portalProfile == "operations" || teamPortal is not null && runtimeTelemetry is not null))
            {
                app.MapGet(portalProfile == "operations" ? "/" : "/operations", () => Results.Content(Dashboard.Page(telemetry is not null, runtimeTelemetry is not null), "text/html; charset=utf-8"));
                app.MapGet("/dashboard.js", () => Results.Content(Dashboard.Script, "text/javascript; charset=utf-8"));
                app.MapGet("/dashboard.css", () => Results.Content(Dashboard.Style, "text/css; charset=utf-8"));
            }
            if (consolePortal is null && teamPortal is not null)
                TeamPortal.Map(app, teamPortal);
            consolePortal?.Map(app);
            app.MapGet("/health/live", () => Results.Ok());
            using var readiness = new SemaphoreSlim(1);
            async Task<bool> Ready(CancellationToken token) => queue.Ready &&
                (database == null || await DatabaseReadyAsync(database, readiness, token));
            app.MapGet("/health/ready", async (CancellationToken token) =>
            {
                if (!await Ready(token))
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                return api.Health();
            });
            app.MapGet("/api/v1/tasks/{id:guid}", async (HttpRequest request, Guid id) =>
            {
                var result = api.Status(request.Headers.Authorization, id);
                return await api.Deliver(request.HttpContext, result, () => telemetry?.Observe(id));
            });
            app.MapPut("/api/v1/tasks/{id:guid}", async (HttpRequest request, Guid id) =>
            {
                var result = api.Submit(request.Headers.Authorization, id, request.ContentLength,
                    request.Headers.ContainsKey("Transfer-Encoding"));
                return await api.Deliver(request.HttpContext, result, () => telemetry?.Observe(id));
            });
            if (runtimeTelemetry is not null)
                RuntimeObservationApi.Map(app, api, runtimeTelemetry, queue, rehearsalDatabase,
                    scheduling is PostgreSqlOrchestrationPersistence ledger ? async (operations, token) =>
                        (await ledger.ReadIncidentsAsync(operations, token)).Count(row =>
                            row.State is "Open" or "Escalated" or "Acknowledged") : null);
            if (catalogueEvidence != null && (identity == null ||
                Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE") == null))
                throw new InvalidOperationException("Model catalogue disclosures require installation identity and grants.");
            startupStage = "management-routes";
            if (identity is not null)
            {
                MapIdentity(app, identity, questions);
                if (personalIdentity is not null)
                    LocalPersonalIdentityApi.Map(app, personalIdentity, (IOwnerBootstrapFenceStore)scheduling!,
                        (IGovernanceDecisionJournal)scheduling!, port, nativeEngineering is not null,
                        managedPersonal ? ManagedPersonalScopes : null);

                string[] ManagedPersonalScopes()
                {
                    var declaration = AbsolutePath("INSTALLATION_GRANTS_FILE");
                    var principal = personalIdentity!.Principal;
                    var scopes = InstallationManagementApi.PersonalManagedScopes(declaration, principal, principal);
                    return publicationFile is null ? scopes :
                        [.. scopes, "workflow:review", "workflow:approve-publication"];
                }
                var modelCatalogue = catalogueEvidence == null ? null : new InstalledModelCatalogue(catalogueEvidence,
                    operationConfiguration.Deployment!.Value, id => catalog?.CredentialRoute(id) != null, clock);
                var references = providerCredentials == null || operationConfiguration.Deployment is not {} installation ||
                    Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE") == null
                    ? null : new InstalledCredentialReferences(installation,providerCredentials,id=>catalog?.CredentialRoute(id));
                var reconciliation = workspaceEnabled && scheduling is IOrchestrationPersistence executionReceipts
                    ? new WorkspaceReconciliation(scheduling, executionReceipts.GetExecutionAsync, clock) { Providers = engineeringProviders } : null;
                var infrastructure = new InstallationInfrastructure(catalog, engineeringFile, generations, workerCount);
                if (Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_QUALIFICATION_FILE") is { } qualificationFile)
                {
                    if (!OperatingSystem.IsMacOS() || !personalPreSubmit || personalIdentity is not { AccountBacked: true } ||
                        catalog is null || engineeringProviders is null || scheduling is not IOrchestrationPersistence qualificationPersistence)
                        throw new InvalidOperationException("Personal qualification requires the installed closed subscription workflow.");
                    var qualificationPin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_LOCAL_QUALIFICATION_SHA256")!;
                    var qualification = PersonalQualificationApi.Load(qualificationFile, qualificationPin, personalIdentity.Principal);
                    var provider = qualification.Scope.Route.ProviderId;
                    var grants = AbsolutePath("INSTALLATION_GRANTS_FILE");
                    PersonalQualificationApi.Map(app, qualificationFile, qualificationPin, qualification, identity, Transport,
                        scheduling, qualificationPersistence, engineeringProviders, () => catalog.CredentialRoute(provider),
                        () => infrastructure.Current() && epoch?.Current() != false && !catalog.Controls.ProviderDisabled(provider) &&
                            InstallationGrantActivation.Read(grants, personalIdentity.Principal).Grants.Any(grant =>
                                grant.Principal == personalIdentity.Principal && grant.Operation == InstallationManagementApi.Providers &&
                                grant.Workspace is null && (grant.ExpiresAtUtc is null || grant.ExpiresAtUtc > DateTimeOffset.UtcNow)),
                        TimeProvider.System);
                }
                InstallationManagementApi.MapWithInfrastructure(app, identity, scheduling as IGovernanceDecisionJournal, operationConfiguration,
                    runtimeTelemetry, Ready, Transport, engineeringProviders, id => catalog?.ConfiguredModel(id), generations,references,reconciliation,
                    infrastructure, queue, epoch is null ? null : epoch.Current,
                    workspaceEnabled ? scheduling as ITeamWorkspaceCreation : null,
                    holdRegistrationEpoch: providerEpoch is null ? null : providerEpoch.HoldActiveEpoch, exceptionRegistry: eligibility,
                    telemetryProfiles: telemetryProfiles, modelCatalogue: modelCatalogue, qualifiedRoute: id => catalog?.CredentialRoute(id));
                if (identity.Owner is not null && scheduling is IOperationalSecurityStore governanceAudit)
                    ConfiguredGuardrailExceptionApi.Map(app, identity, governanceAudit, Transport);
                if (eligibility is not null)
                    OperationExceptionApi.Map(app, identity, (PostgreSqlOrchestrationPersistence)scheduling!, eligibility, Transport);
                if (workspaceEnabled)
                {
                    Func<EngineeringIntentExecution, Guid, CancellationToken, Task<EngineeringCandidate?>>? protectedReview =
                        localBuildFile is not null && catalog is not null ? catalog.ReadBuildActivityReviewAsync : null;
                    if (runtimeTelemetry is not null && scheduling is PostgreSqlOrchestrationPersistence observations)
                        WorkspaceObservabilityApi.Map(app, observations, workflow, identity, Transport, rehearsalDatabase, runtimeTelemetry, protectedReview);
                    if (identity.Owner != null && scheduling is IPersonalWorkspaceStore personal)
                        PersonalWorkspaceApi.Map(app, personal, identity, Transport);
                    WorkspaceApi.MapHosted(app, scheduling!, identity, Transport, protectedReview);
                    if (projectsMode is not null && scheduling is IEngineeringProjectStore projectStore)
                    {
                        EngineeringProjectsApi.Map(app, projectStore, identity, Transport,
                            allowPersonalProjects: projectsMode == "personal-and-shared");
                        EngineeringProjectMembersApi.Map(app, projectStore, identity, Transport);
                        if (profilePolicies is not null)
                        {
                            EngineeringCodeProfilesApi.Map(app, projectStore, identity, Transport, profilePolicies,
                                exposeRemoteSource: remoteSourcePolicies is not null && (localBuildFile is not null || personalPreSubmit));
                            if (workflow is not null && projectStore is IEngineeringRunIntentStore intents)
                                EngineeringWorkflowApi.MapIntents(app, intents, profilePolicies, workflow.Controls, identity, Transport);
                            if (workflow is not null && localSource is not null && projectStore is IEngineeringRunSourceStore sources)
                                EngineeringWorkflowApi.MapLocalSource(app, sources, profilePolicies, localSource, workflow.Controls, identity, Transport,
                                    allowLocal: localSourcePolicies is not null, allowRemote: remoteSourcePolicies is not null,
                                    allowLoopbackFixture: catalog?.AllowsLoopbackSourceFixture == true, allowDirectLocal: localEngineering);
                            if (localBuildFile is not null && workflow is not null && localSource is not null && catalog is not null &&
                                projectStore is IEngineeringRunSourceStore localBuildStore)
                            {
                                EngineeringWorkflowApi.MapLocalExecution(app, localBuildStore, profilePolicies, workflow, identity, Transport,
                                    app.Lifetime.ApplicationStopping, allowRemote: remoteSourcePolicies is not null,
                                    allowDirectLocal: localEngineering);
                                EngineeringWorkflowApi.MapLocalDelivery(app, localBuildStore, profilePolicies,
                                    new LocalEngineeringDelivery(localSource), workflow.Controls, identity, Transport,
                                    catalog.ReadLocalVerifiedBuildAsync, app.Lifetime.ApplicationStopping, catalog.LocalBuildPolicyCurrent,
                                    allowLocalDelivery: localSourcePolicies is not null,
                                    allowRemoteReview: remoteSourcePolicies is not null, allowDirectLocal: localEngineering,
                                    localApplyEnabled: nativeEngineering is null ? null : () =>
                                        nativeEngineering.AllowLocalApply && workflow.Controls.AdmissionEnabled && workflow.Controls.DispatchEnabled,
                                    readSource: localEngineering ? localSource.ReadAsync : null);
                                if (!OperatingSystem.IsWindows())
                                    githubTrigger?.Map(app, backlog!, localBuildStore, profilePolicies, workflow, localSource, Transport,
                                        currentSourceAuthority, catalog.IsOfflineRehearsal);
                            }
                        }
                    }
                    if (identity.Owner != null && scheduling is PostgreSqlOrchestrationPersistence exceptionHistory)
                        GuardrailHistoryApi.Map(app, identity, exceptionHistory, Transport, epoch is null ? null : epoch.HoldActiveEpoch);
                    var providerGrants = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE");
                    WorkspaceProviderPolicyApi.Baseline? InstalledProviders()
                    {
                        if (engineeringProviders == null || catalog == null || !infrastructure.Current()) return null;
                        var state = operationConfiguration.Deployment is { } deployment &&
                            scheduling is ISubscriptionInputLimitConfiguration limits
                            ? limits.ReadSubscriptionInputLimitsAsync(deployment, CancellationToken.None).GetAwaiter().GetResult()
                            : null;
                        return WorkspaceProviderPolicyApi.FromInstallation(engineeringProviders, catalog.RunningFileDigest,
                            operationConfiguration, workflow?.Controls, provider =>
                                catalog.QualifiedRegistrationCurrent(provider) &&
                                catalog.CredentialRoute(provider) is { Evidence.ModelRevision: { } modelRevision } route
                                    ? new WorkspaceModelRevision(provider, route.Route.Model, modelRevision, route.EvidenceDigest.ToLowerInvariant(), route.Funding.ToString()) : null,
                            provider =>
                            {
                                var route = catalog.CredentialRoute(provider);
                                if (route?.LocalSubscriptionLimits is null) return null;
                                var configured = state?.Ceilings.SingleOrDefault(item => item.Provider == provider);
                                return new(provider, route.EffectiveDeploymentInput(configured?.Limits),
                                    configured is null && route.Evidence.SubscriptionInputLimits is null ? "default" : "route");
                            });
                    }
                    CryptoEvidence ProviderTransport(HttpContext context) =>
                        epoch?.Current() == false ? CryptoEvidence.Unverified : Transport(context);
                    WorkspaceProviderPolicyApi.Map(app, identity, scheduling!, providerGrants,
                        operationConfiguration.Deployment, InstalledProviders, ProviderTransport, epoch is null ? null : epoch.HoldActiveEpoch,
                        managedPersonal ? personalIdentity!.Principal : null);
                    ProviderReadinessApi.InstallationFacts? ReadinessFacts() => !infrastructure.Current() ? null :
                        ProviderReadinessApi.FromInstallation(engineeringProviders,
                            workflow?.Controls.DispatchEnabled ?? operationConfiguration.DispatchEnabled,
                            provider => operationConfiguration.DisabledProviders.Contains(provider) || workflow?.Controls.ProviderDisabled(provider) == true,
                            provider => catalog?.ConfiguredModel(provider), provider => catalog?.RunsInProcess(provider) == true,
                            provider => catalog?.CredentialRoute(provider));
                    ProviderReadinessApi.CredentialFacts ReadinessCredential(string provider, bool verify) =>
                        ProviderReadinessApi.ReadCredential(references, providerCredentials is not null, catalog?.CredentialRoute(provider), provider, verify);
                    var readinessGrants = ProviderReadinessApi.GrantAuthority.ForInstallation(providerGrants, operationConfiguration.Deployment);
                    var senderObservedConfigShas = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);
                    var senderControlClient = bedrockHostConfig is { IsSenderRouted: true }
                        ? bedrockHostConfig.CreateSenderControlClient()
                        : null;
                    BedrockSnapshotBinding? BedrockBinding(string provider)
                    {
                        var activeCatalog = generations?.Running ?? catalog;
                        var route = activeCatalog?.CredentialRoute(provider);
                        if (route?.Evidence.Native is not { Protocol: Confluxor.Worker.Inference.NativeInferenceRoute.Converse } native)
                            return null;
                        var account = route.Evidence.BedrockPricing?.Account ?? bedrockHostConfig?.ExpectedAccountId ?? string.Empty;
                        var region = native.Region ?? string.Empty;
                        var refVersion = references?.List().References.SingleOrDefault(r => r.Provider == provider)?.Version.ToString("D") ?? string.Empty;
                        var activeConfigSha = senderControlClient is not null
                            ? senderObservedConfigShas.GetValueOrDefault(provider, string.Empty)
                            : bedrockHostConfig?.ReadActiveConfigurationSha256() ?? string.Empty;
                        var credVersion = string.IsNullOrEmpty(activeConfigSha) ? refVersion : $"{refVersion}|{activeConfigSha}";
                        var routeIdentity = string.Join('|',
                            native.Protocol,
                            native.Endpoint.AbsoluteUri,
                            route.Endpoint.AbsoluteUri,
                            native.Model,
                            region,
                            native.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            route.EvidenceDigest);
                        return new(
                            credVersion,
                            routeIdentity,
                            account,
                            region,
                            Endpoint: native.Endpoint.AbsoluteUri,
                            Protocol: native.Protocol,
                            RouteFingerprint: route.EvidenceDigest,
                            MaxCallDuration: TimeSpan.FromSeconds(native.TimeoutSeconds));
                    }
                    var bedrockProviderId = engineeringProviders?.ListRegistered()
                        .FirstOrDefault(r => (generations?.Running ?? catalog)?.CredentialRoute(r.Capabilities.ProviderId)?.Evidence.Native?.Protocol ==
                            Confluxor.Worker.Inference.NativeInferenceRoute.Converse)?.Capabilities.ProviderId ?? "bedrock";
                    var bedrockSnapshots = new BedrockPersistedReadinessStore(BedrockBinding);
                    var bedrockEvaluator = new Confluxor.Worker.Inference.BedrockSetupReadinessEvaluator(
                        TimeProvider.System, Confluxor.Worker.Inference.NativeInferenceRoute.Transport);
                    ProviderReadinessApi.Map(app, identity, scheduling!,
                        readinessGrants,
                        ReadinessFacts, ReadinessCredential, ProviderTransport, TimeProvider.System,
                        managedPersonal ? personalIdentity!.Principal : null,
                        bedrockSnapshots);
                    BedrockReadinessEndpoint.Map(app, identity, scheduling!,
                        readinessGrants,
                        requestResolver: ws => (generations?.Running ?? catalog) is { } activeCatalog &&
                            ws == activeCatalog.Workspace && bedrockHostConfig is { IsSenderRouted: false }
                                ? bedrockHostConfig.CreateReadinessRequest(activeCatalog.CredentialRoute(bedrockProviderId))
                                : null,
                        renewalExecutor: bedrockHostConfig is null || senderControlClient is not null
                            ? null
                            : (ws, req) => (generations?.Running ?? catalog) is { } activeCatalog && ws == activeCatalog.Workspace
                                ? Confluxor.Worker.Inference.BedrockCredentialActivation.Activate(
                                    bedrockHostConfig.CreateRenewalRequest(req.ExpectedConfigurationSha256), TimeProvider.System)
                                : new(false, null, null, Confluxor.Worker.Inference.BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                                    "Workspace does not match the configured Bedrock deployment."),
                        bedrockEvaluator,
                        bedrockSnapshots,
                        bedrockProviderId,
                        BedrockBinding,
                        ProviderTransport,
                        TimeProvider.System,
                        managedPersonal ? personalIdentity!.Principal : null,
                        preflightRequestResolver: bedrockHostConfig is null || senderControlClient is not null
                            ? null
                            : (ws, accountId, region, modelId) => (generations?.Running ?? catalog) is { } activeCatalog &&
                                ws == activeCatalog.Workspace
                                    ? bedrockHostConfig.CreateReadinessRequest(
                                        activeCatalog.CredentialRoute(bedrockProviderId), accountId, region, modelId)
                                    : null,
                        stageExecutor: bedrockHostConfig is null || senderControlClient is not null
                            ? null
                            : (ws, req) => (generations?.Running ?? catalog) is { } activeCatalog && ws == activeCatalog.Workspace
                                ? Confluxor.Worker.Inference.BedrockCredentialActivation.Stage(
                                    bedrockHostConfig.CreateStageRequest(
                                        req.AccessKeyId, req.SecretAccessKey, req.SessionToken, req.ExpirationUtc),
                                    TimeProvider.System)
                                : new(false, null, null, Confluxor.Worker.Inference.BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                                    "Workspace does not match the configured Bedrock deployment."),
                        renewalRequestFactory: bedrockHostConfig is null || senderControlClient is not null
                            ? null
                            : (ws, expectedSha) => (generations?.Running ?? catalog) is { } activeCatalog && ws == activeCatalog.Workspace
                                ? bedrockHostConfig.CreateRenewalRequest(expectedSha)
                                : null,
                        asyncReadinessEvaluator: senderControlClient is null
                            ? null
                            : async (ws, ct) => (generations?.Running ?? catalog) is { } activeCatalog && ws == activeCatalog.Workspace
                                ? await senderControlClient.EvaluateReadinessAsync(cancellationToken: ct)
                                : null,
                        asyncPreflightEvaluator: senderControlClient is null
                            ? null
                            : async (ws, accountId, region, modelId, ct) => (generations?.Running ?? catalog) is { } activeCatalog && ws == activeCatalog.Workspace
                                ? await senderControlClient.EvaluatePreflightAsync(accountId, region, modelId, ct)
                                : null,
                        asyncStageExecutor: senderControlClient is null
                            ? null
                            : async (ws, req, ct) => (generations?.Running ?? catalog) is { } activeCatalog && ws == activeCatalog.Workspace
                                ? await senderControlClient.StageAsync(req, ct)
                                : new(false, null, null, Confluxor.Worker.Inference.BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                                    "Workspace does not match the configured Bedrock deployment."),
                        asyncRenewalExecutor: senderControlClient is null
                            ? null
                            : async (ws, req, ct) => (generations?.Running ?? catalog) is { } activeCatalog && ws == activeCatalog.Workspace
                                ? await senderControlClient.RenewAsync(req.ExpectedConfigurationSha256, ct)
                                : new(false, null, null, Confluxor.Worker.Inference.BedrockReadinessFailureCode.SenderRoleMissingOrDenied,
                                    "Workspace does not match the configured Bedrock deployment."),
                        onObservedConfigurationSha: senderControlClient is null
                            ? null
                            : (provider, sha) =>
                            {
                                if (string.IsNullOrEmpty(sha)) senderObservedConfigShas.TryRemove(provider, out _);
                                else senderObservedConfigShas[provider] = sha;
                            });
                    WorkspaceProviderDelegationApi.Map(app, scheduling!, identity, providerGrants,
                        operationConfiguration.Deployment, InstalledProviders, ProviderTransport);
                    WorkspaceGovernanceDelegationApi.Map(app, scheduling!, identity, providerGrants,
                        operationConfiguration.Deployment, ProviderTransport, epoch is null ? null : epoch.HoldActiveEpoch);
                    WorkspaceClientApi.MapHosted(app, scheduling!, identity, Transport, backlog is not null, runtimeTelemetry is not null);
                    if (scheduling is IPersonalGovernanceReader personalGovernance)
                        PersonalGovernanceApi.Map(app,personalGovernance,context=>identity.Authorize(context.Request.Headers.Authorization,
                            "workspace:read",ApiIdentityKind.User,epoch?.Current() == false ? CryptoEvidence.Unverified : Transport(context)),
                            epoch is null ? null : epoch.HoldActiveEpoch);
                    if (reconciliation != null) ReconciliationApi.Map(app, reconciliation, identity, Transport);
                    if (reporting is not null) OutcomeReportingApi.Map(app, reporting, identity, Transport, requireDurable: true);
                }
                if (workflow is not null)
                    EngineeringWorkflowApi.MapHosted(app, workflow, identity, Transport, requestEffects.Token);
                if (backlog is not null)
                    BacklogApi.Map(app, scheduling!, backlog, identity, Transport, clock, requestEffects.Token,
                        requireDurableAuthority: true);
            }
            telemetry?.Map(app, api);
            if (recoveredMembership is not null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await ((PostgreSqlOrchestrationPersistence)scheduling!).ReconcileRecoveredMembershipAsync(
                    recoveredMembership.Events, recoveredMembership.Cutoff, recoveredMembership.ObservedAt,
                    membershipDigest!, recoveryCutoff!, deadline.Token);
            }
            if (bootstrapWorkspace is not null || bootstrapAdmin is not null)
            {
                if (!workspaceEnabled || !Guid.TryParseExact(bootstrapWorkspace, "D", out var workspace) ||
                    !Guid.TryParseExact(bootstrapAdmin, "D", out var administrator) ||
                    !identity!.IsVerifiedUser(administrator))
                    throw new InvalidOperationException("Workspace bootstrap requires operator configuration and a linked user.");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var status = scheduling is PostgreSqlOrchestrationPersistence declared
                    ? await declared.BootstrapDeclaredWorkspaceAsync(workspace, administrator, deadline.Token)
                    : await scheduling!.TransactAsync(tx => tx.BootstrapWorkspace(workspace, administrator), deadline.Token);
                if (status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied))
                    throw new InvalidOperationException("Workspace bootstrap was denied.");
            }
            if (backlog is not null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await backlog.InitializeAsync(deadline.Token);
            }
            else if (workspaceEnabled)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if ((await scheduling!.ReadAsync(deadline.Token)).WorkSources.Any(source => source.Enabled))
                    await new WorkSourceBacklog(scheduling, [], clock).InitializeAsync(deadline.Token);
            }
            if (workflow is not null)
            {
                using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                if (catalog is not null && !GitScratchScope.Reconcile(catalog.OutputDirectory, startup.Token) ||
                    !await workflow.ReconcileExecutionAsync(startup.Token))
                    throw new InvalidOperationException("The approved engineering executor is unavailable or requires reconciliation.");
            }
            if (scheduling is PostgreSqlOrchestrationPersistence durableControl)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await durableControl.RecordExpiredGuardrailsAsync(deadline.Token);
                await durableControl.RecordControlProfileAsync(runtimeTelemetry?.ProcessInstance ?? Guid.NewGuid(),
                    operationConfiguration.AdmissionEnabled, operationConfiguration.DispatchEnabled,
                    operationConfiguration.PublicationEnabled, operationConfiguration.DisabledProviders.Length,
                    operationConfiguration.PolicyDigest(), operationConfiguration.Deployment, deadline.Token);
            }
            startupStage = "listener";
            await app.StartAsync();
            startupStage = null;
            await app.WaitForShutdownAsync();
            if (Volatile.Read(ref engineeringFault) == 0) return 0;
            Console.Error.WriteLine("Management service stopped after an engineering polling failure.");
            return 1;
        }
        catch (Exception error)
        {
            var category = error switch
            {
                PostgreSqlPersistenceException => "persistence",
                UnauthorizedAccessException => "authorization",
                AuthenticationException => "tls",
                System.Security.Cryptography.CryptographicException when startupStage == "listener-credential" => "tls",
                ArgumentException or FormatException or System.Text.Json.JsonException => "configuration",
                IOException => "io",
                TimeoutException => "timeout",
                OperationCanceledException => "cancelled",
                InvalidDataException => "configuration",
                InvalidOperationException => "invalid-state",
                _ => "unexpected"
            };
            Console.Error.WriteLine($"Management service startup or shutdown failed [{category}].");
            if (startupStage is not null)
                Console.Error.WriteLine($"Management startup stage [{startupStage}].");
            if (startupStage == "managed-execution-provisioning")
                Console.Error.WriteLine("Check the managed compute plan file and SHA-256, selected catalog, verified workspace administrator and existing capacity. Keep dispatch disabled until the plan is valid.");
            return 1;
        }
        finally
        {
            publisherLifetime?.Dispose();
            if (engineeringProviders is not null)
            {
                using var disposal = CancellationTokenSource.CreateLinkedTokenSource(shutdownBudget.Token);
                disposal.CancelAfter(TimeSpan.FromSeconds(15));
                try { await engineeringProviders.DisposeAsync().AsTask().WaitAsync(disposal.Token); }
                catch (OperationCanceledException) when (disposal.IsCancellationRequested)
                {
                    Console.Error.WriteLine("Engineering provider shutdown left outstanding operations for reconciliation.");
                }
            }
        }
    }

    private static ManagementAccess LoadManagementAccess(string? backend)
    {
        if (backend != "windows-file")
            return ManagementAccess.Load(backend, Environment.GetEnvironmentVariable, Console.In);
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("The Windows management grant backend is unavailable.");
        return WindowsManagementStorage.LoadManagementAccess(AbsolutePath("WINDOWS_GRANT_FILE"));
    }

    private static async Task<bool> DatabaseReadyAsync(PostgreSqlConnectionSource database,
        SemaphoreSlim readiness, CancellationToken token)
    {
        if (!readiness.Wait(0))
            return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await using var checkout = await database.OpenRuntimeCheckoutAsync(timeout.Token);
            return true;
        }
        catch (Exception error) when (error is NpgsqlException or InvalidOperationException or
            TimeoutException or OperationCanceledException)
        {
            return false;
        }
        finally
        {
            readiness.Release();
        }
    }

    internal static X509Certificate2 LoadEpochListener(CredentialEpochFence? epoch)
    {
        var versions = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_TLS_VERSIONS");
        var storePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WINDOWS_CERT_SHA256");
        if (storePin == "credential-epoch")
        {
            if (!OperatingSystem.IsWindows() || versions != null || epoch == null ||
                Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CERT_PEM") != null ||
                Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_KEY_PEM") != null)
                throw new InvalidOperationException("The epoch-selected certificate store requires a Windows listener.");
            return WindowsManagementStorage.LoadCertificate(epoch.ArtifactPin("management-tls"));
        }
        if (versions == null) return LoadListenerCertificate();
        if (OperatingSystem.IsWindows() || storePin != null ||
            Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CERT_PEM") != null ||
            Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_KEY_PEM") != null)
            throw new InvalidOperationException("Select a single listener credential source.");
        var directory = EpochArtifactMount.DirectoryFor(epoch, "management-tls", versions);
        using var certificate = PosixPrivateStorage.OpenDeploymentFile(Path.Combine(directory, "listener.pem"));
        if (certificate.Length is < 1 or > 262144) throw new InvalidDataException("Invalid listener certificate.");
        var pem = new byte[(int)certificate.Length];
        certificate.ReadExactly(pem);
        if (certificate.ReadByte() != -1) throw new InvalidDataException("Listener certificate changed.");
        var publicPem = new System.Text.UTF8Encoding(false,true).GetString(pem);
        using var leaf = X509Certificate2.CreateFromPem(publicPem);
        epoch!.RequireArtifact("management-tls",leaf.RawData);
        return LoadListenerKeyPair(publicPem, Path.Combine(directory, "listener.key"));
    }

    private static X509Certificate2 LoadListenerCertificate()
    {
        var storePin = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WINDOWS_CERT_SHA256");
        if (OperatingSystem.IsWindows())
        {
            if (storePin is null || Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_CERT_PEM") is not null ||
                Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_KEY_PEM") is not null)
                throw new InvalidOperationException("Windows requires a purpose-selected LocalMachine certificate.");
            return WindowsManagementStorage.LoadCertificate(storePin);
        }
        if (storePin is not null) throw new InvalidOperationException("Windows certificate store unavailable.");
        return LoadListenerKeyPair(File.ReadAllText(AbsolutePath("CERT_PEM")), AbsolutePath("KEY_PEM"));
    }

    private static X509Certificate2 LoadListenerKeyPair(string publicPem, string keyPath)
    {
        var keyBytes = new byte[65537];
        var keyChars = new char[65536];
        try
        {
            var length = PostgreSqlMountedCredential.ReadListenerKey(keyPath, keyBytes);
            var chars = new System.Text.UTF8Encoding(false, true).GetChars(keyBytes.AsSpan(0, length), keyChars);
            return X509Certificate2.CreateFromPem(publicPem, keyChars.AsSpan(0, chars));
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(keyBytes);
            Array.Clear(keyChars);
        }
    }

    internal static CryptoEvidence Transport(HttpContext context) =>
        context.Features.Get<CredentialEpochFence>()?.Current() == false ? CryptoEvidence.Unverified :
        context.Features.Get<HybridIngress>() is not null ? CryptoEvidence.VerifiedHybrid :
        context.Features.Get<ITlsHandshakeFeature>()?.Protocol is SslProtocols.Tls12 or SslProtocols.Tls13
            ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified;

    private static void MapIdentity(WebApplication app, ManagementIdentity identity, ClarificationApi? questions)
    {
        app.MapGet("/health/identity-crypto", (HttpContext context) =>
        {
            var status = identity.DescribeCrypto(Transport(context));
            return Results.Json(new
            {
                policyVersion = identity.PolicyVersion,
                transportKeyEstablishment = status.TransportKeyEstablishment.ToString(),
                tokenSignature = status.TokenSignature.ToString()
            });
        });
        var disclosure = app.Services.GetService<SelfIdentityDisclosure>() ?? SelfIdentityDisclosure.Standalone;
        app.MapGet(SelfIdentityDisclosure.User.Route, (Func<HttpContext, Task<IResult>>)(context =>
            disclosure.WriteAsync(context, identity, SelfIdentityDisclosure.User, Transport)));
        app.MapGet(SelfIdentityDisclosure.Service.Route, (Func<HttpContext, Task<IResult>>)(context =>
            disclosure.WriteAsync(context, identity, SelfIdentityDisclosure.Service, Transport)));
        if (questions is not null)
            questions.Map(app, context => Transport(context), identity);
    }

    internal static PostgreSqlConnectionSource CreateClarificationDatabase(bool rehearsal, bool windowsService, CredentialEpochFence? epoch, bool rehearsalTls = false)
    {
        var host = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_DB_HOST");
        if (rehearsal && host is not (null or "127.0.0.1"))
            throw new InvalidOperationException("Disposable rehearsal databases require IPv4 loopback.");
        var purpose = rehearsal ? PostgreSqlConnectionPurpose.TestRuntime : PostgreSqlConnectionPurpose.ProductionRuntime;
        var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
        var (database, login) = deployment.GetConnectionIdentity(purpose);
        var secretDirectory = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_DB_SECRET_DIRECTORY");
        var windowsDirectory = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_WINDOWS_DB_SECRET_DIRECTORY");
        var password = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_DB_PASSWORD");
        if (epoch?.Selects("postgres-login") == true)
        {
            if (password is not null || (secretDirectory is null) == (windowsDirectory is null))
                throw new InvalidOperationException("A PostgreSQL login epoch requires one versioned private credential directory.");
            using var approved = epoch.OpenApprovedPublicArtifact("postgres-login", AbsolutePath("DB_LOGIN_REFERENCE"), 512);
            var version = PostgreSqlLoginEpoch.ReadVersion(approved, database, login);
            if (secretDirectory is not null) secretDirectory = Path.Combine(secretDirectory, version);
            if (windowsDirectory is not null) windowsDirectory = Path.Combine(windowsDirectory, version);
        }
        if (windowsService && windowsDirectory is null)
            throw new InvalidOperationException("The Windows service requires a private database credential directory.");
        if (windowsDirectory is not null)
        {
            if (secretDirectory is not null || password is not null)
                throw new InvalidOperationException("Select one management database credential source.");
            if (!OperatingSystem.IsWindows())
                throw new InvalidOperationException("The Windows database credential backend is unavailable.");
            password = WindowsManagementStorage.LoadDatabasePassword(windowsDirectory, rehearsal);
        }
        if (secretDirectory is not null)
        {
            if (password is not null)
                throw new InvalidOperationException("Select one management database credential source.");
            password = PostgreSqlMountedCredential.Read(secretDirectory, rehearsal ? "test-runtime" : "production-runtime");
        }
        var rootFile = EpochArtifactMount.DatabaseTrust(epoch);
        var options = new PostgreSqlConnectionOptions(purpose, rehearsal && !rehearsalTls ? PostgreSqlTlsMode.DisableOnLoopback : PostgreSqlTlsMode.VerifyFull, deployment,
            PostgreSqlMigrationLineage.PortableV1)
        {
            RequireDecisionRetention = true,
            RequireGovernanceArchive = true,
            Host = rehearsal ? "127.0.0.1" : host ?? "localhost",
            Port = ReadInteger("DB_PORT", 5432, 1, 65535),
            Database = database,
            Username = login,
            RootCertificateFile = rootFile,
            TransportPolicy = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_DB_TRANSPORT_POLICY") switch
            {
                null or "compatible" => PostgreSqlTransportPolicy.Compatible,
                "tls13" => PostgreSqlTransportPolicy.Tls13,
                "hybrid-required" => PostgreSqlTransportPolicy.HybridRequired,
                _ => throw new InvalidOperationException("Unknown PostgreSQL transport policy.")
            },
            ApplicationName = "Confluxor Management"
        };
        return PostgreSqlRuntimeEpoch.Create(options,password ?? "",epoch);
    }

    private static ManagementTelemetry? CreateTelemetry(QueueState queue, ManagementAccess access)
    {
        // No retention or capacity assumptions when telemetry is disabled.
        var retentionSeconds = ReadInteger("TELEMETRY_RETENTION_SECONDS", 0, 1, 31_536_000);
        var capacity = ReadInteger("TELEMETRY_CAPACITY", 0, 1, 100_000);
        if (retentionSeconds == 0 && capacity == 0) return null;
        if (retentionSeconds == 0 || capacity == 0)
            throw new InvalidOperationException("Management telemetry requires retention and capacity.");
        var clock = TimeProvider.System;
        return new(queue, access, new TelemetryJournal(clock, TimeSpan.FromSeconds(retentionSeconds), capacity), clock);
    }

    private static string AbsolutePath(string name)
    {
        var value = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_" + name);
        return value is not null && Path.IsPathFullyQualified(value)
            ? value
            : throw new InvalidOperationException("Management requires absolute paths.");
    }

    private static int ReadInteger(string name, int fallback, int minimum, int maximum)
    {
        var value = Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_" + name);
        if (value is null) return fallback;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
            parsed >= minimum && parsed <= maximum ? parsed :
            throw new InvalidOperationException("Management setting outside its allowed range.");
    }
}

internal sealed class GuardrailRestoration(PostgreSqlOrchestrationPersistence persistence) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            await persistence.RecordExpiredGuardrailsAsync(deadline.Token);
        }
    }
}

internal sealed class ManagementPump(QueueState queue, TimeSpan interval, ManagementTelemetry? telemetry, bool dispatchEnabled) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (dispatchEnabled) queue.ProcessOne(stoppingToken);
                telemetry?.Expire();
            }
            catch (IOException)
            {
                // Queue readiness is latched off. Restart requires operator diagnosis.
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }
}


internal sealed class EngineeringPump(EngineeringWorkflowService workflow, TimeSpan interval, int workers, RuntimeTelemetry? telemetry = null) : BackgroundService
{
    // Leave time in the 15-second host shutdown budget for cooperative cancellation
    // and cleanup after the drain window.
    internal static readonly TimeSpan DrainWindow = TimeSpan.FromSeconds(8);

    internal Action? StopHost { get; init; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var effects = new CancellationTokenSource();
        using var polling = new CancellationTokenSource();
        var drainStarted = 0;
        using var drain = stoppingToken.Register(BeginDrain);
        await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => PollAsync()));

        void BeginDrain()
        {
            workflow.Controls.StopAll();
            if (Interlocked.Exchange(ref drainStarted, 1) != 0) return;
            effects.CancelAfter(DrainWindow);
            polling.Cancel();
        }

        async Task PollAsync()
        {
            using var timer = new PeriodicTimer(interval);
            telemetry?.WorkerReady(1);
            try
            {
                while (await timer.WaitForNextTickAsync(polling.Token))
                {
                    polling.Token.ThrowIfCancellationRequested();
                    telemetry?.WorkerBusy(1);
                    try { await workflow.RunNextEngineeringAsync(effects.Token); }
                    finally { telemetry?.WorkerBusy(-1); }
                }
            }
            catch (OperationCanceledException) when (polling.IsCancellationRequested) { }
            catch
            {
                // A broken iteration closes the same fences as a supervisor stop.
                // Sibling iterations get the same opportunity to record effects.
                BeginDrain();
                StopHost?.Invoke();
                throw;
            }
            finally { telemetry?.WorkerReady(-1); }
        }
    }
}
