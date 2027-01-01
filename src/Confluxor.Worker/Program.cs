using Confluxor.Worker;
using Confluxor.Worker.Management;
using Confluxor.Worker.WorkSources;

if (args is [var operation, var directory, var provider, var model] && operation is "provider-login" or "provider-reauthorize" or "provider-refresh")
    return await Confluxor.Worker.Inference.ChatGptCredentialStore.Run(operation, directory, provider, model);

if (args is ["provider-refresh", var refreshDirectory, var refreshProvider, var refreshModel, "--build-policies", var inventoryPath, var inventoryPin])
    return await Confluxor.Worker.Inference.ChatGptCredentialStore.Run("provider-refresh", refreshDirectory, refreshProvider, refreshModel,
        buildPolicyInventory: (inventoryPath, inventoryPin));

if (args is ["provider-logout", var logoutDirectory, var logoutProvider, var logoutModel])
    return Confluxor.Worker.Inference.ChatGptCredentialStore.Logout(logoutDirectory, logoutProvider, logoutModel);

if (args is ["provider-check-registered-model", var registrationDirectory, var registeredProvider, var registeredModel])
    return await Confluxor.Worker.Inference.ChatGptCredentialStore.CheckModelAsync(registrationDirectory, registeredProvider, registeredModel);

if (args is ["provider-observe-personal-subscription", var observationDirectory, var observationSettingsPin]
    && OperatingSystem.IsMacOS())
    return await Confluxor.Worker.Inference.PersonalSubscriptionQualification.RunAsync(observationDirectory, observationSettingsPin);

if (args is ["provider-enroll-personal-receiver", var receiver, var receiverSettings, var inventory, var selection]
    && OperatingSystem.IsMacOS())
    return Confluxor.Worker.Inference.PersonalProviderEnrollment.Run(receiver, receiverSettings, inventory, selection);

if (args is ["provider-enroll-personal-receiver", "--sender-route", var installedRoute, var enrolledSettings, var guardedInventory, var guardedSelection]
    && OperatingSystem.IsMacOS())
    return Confluxor.Worker.Inference.PersonalProviderEnrollment.RunGuarded(installedRoute, enrolledSettings, guardedInventory, guardedSelection);

if (args is ["verify-protected-remote-source", var policyDirectory, var scratchDirectory, var policyPin,
    var workspaceValue, var repositoryValue, var principalValue, var expectedTree])
{
    if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
        !Guid.TryParseExact(workspaceValue, "D", out var workspace) ||
        !Guid.TryParseExact(repositoryValue, "D", out var repository) ||
        !Guid.TryParseExact(principalValue, "D", out var principal))
        return 2;

    try
    {
        var capture = new Confluxor.Worker.Workflows.LocalDirectorySourceCapture(policyDirectory, scratchDirectory);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        if (await capture.VerifyProtectedRemoteSourceAsync(policyPin, workspace, repository, principal, expectedTree,
                deadline.Token, observeStatus: (operation, status) =>
                    Console.Error.WriteLine(FormattableString.Invariant($"Protected remote source {operation}: HTTP {status}."))))
        {
            Console.WriteLine("Protected remote source matches the pinned commit and expected tree.");
            return 0;
        }
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
    {
        // Keep credentials, filesystem data and remote response text out of diagnostics.
    }
    Console.Error.WriteLine("Protected remote source verification was unavailable or did not match.");
    return 1;
}

if (args is ["provider-restore-personal-subscription-output", var restoredSender, var restoredGrant, var restoredPin,
    var outputPolicyPath, var outputPolicyPin, var restoredLimit] && OperatingSystem.IsMacOS() &&
    int.TryParse(restoredLimit, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var restoredTokens))
    return Confluxor.Worker.Inference.SenderSubscriptionActivation.Run(restoredSender, restoredGrant, restoredPin,
        restoredTokens, outputPolicyPath, outputPolicyPin);

if (args is ["provider-narrow-personal-subscription-output", var narrowedSender, var narrowedGrant, var narrowedPin, var outputLimit]
    && OperatingSystem.IsMacOS() && int.TryParse(outputLimit, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var tokens))
    return Confluxor.Worker.Inference.SenderSubscriptionActivation.Run(narrowedSender, narrowedGrant, narrowedPin, tokens);

if (args is ["provider-activate-subscription-sender", var activationDirectory, var grantDirectory, var configurationDigest]
    && !OperatingSystem.IsWindows())
    return Confluxor.Worker.Inference.SenderSubscriptionActivation.Run(activationDirectory, grantDirectory, configurationDigest);

if (args is [var nativeSenderOperation, var receiverDirectory] &&
    nativeSenderOperation is "provider-serve-subscription" or "provider-check-subscription-receiver" or
        "provider-serve-metered" or "provider-check-metered-receiver")
{
    if (!OperatingSystem.IsWindows())
        return await Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost.RunAsync(receiverDirectory,
            checkOnly: nativeSenderOperation is "provider-check-subscription-receiver" or "provider-check-metered-receiver",
            metered: nativeSenderOperation is "provider-serve-metered" or "provider-check-metered-receiver");
    Console.Error.WriteLine("The dedicated provider receiver requires supported POSIX storage.");
    return 2;
}

if (args is ["provider-check-consumed-personal-author", var authorReceiver, var authorReceiverPin,
        var authorJobText, var authorDispatchText, var authorPermit] && OperatingSystem.IsMacOS() &&
    Guid.TryParseExact(authorJobText, "D", out var authorJob) && Guid.TryParseExact(authorDispatchText, "D", out var authorDispatch))
    return await Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost.RunAsync(authorReceiver, checkOnly: true,
        personalSettingsPin: authorReceiverPin, consumedAuthor: new(authorJob, authorDispatch, authorPermit));

if (args is [var pinnedSubscriptionOperation, var pinnedReceiver, var pinnedReceiverSettings, "--transport-sha256", var subscriptionTransportPin] &&
    pinnedSubscriptionOperation is "provider-check-personal-subscription" or "provider-serve-personal-subscription" or
        "provider-check-recovery-personal-subscription" && OperatingSystem.IsMacOS())
    return await Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost.RunAsync(pinnedReceiver,
        checkOnly: pinnedSubscriptionOperation != "provider-serve-personal-subscription", personalSettingsPin: pinnedReceiverSettings,
        subscriptionTransportPin: subscriptionTransportPin,
        recoveryCheck: pinnedSubscriptionOperation == "provider-check-recovery-personal-subscription");

if (args is [var personalSenderOperation, var personalReceiverDirectory, var receiverPin] &&
    personalSenderOperation is "provider-serve-personal-subscription" or "provider-serve-personal-metered" or
        "provider-check-personal-subscription" or "provider-check-personal-metered" or
        "provider-check-recovery-personal-subscription" &&
    OperatingSystem.IsMacOS())
    return await Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost.RunAsync(personalReceiverDirectory,
        checkOnly: personalSenderOperation.StartsWith("provider-check-", StringComparison.Ordinal),
        metered: personalSenderOperation.EndsWith("-metered", StringComparison.Ordinal), personalSettingsPin: receiverPin,
        recoveryCheck: personalSenderOperation == "provider-check-recovery-personal-subscription");

// A personal sender under its own account. It starts only with files that root installed and pinned values.
if (args is [var guardedSenderOperation, var senderService, var senderRoute, var guardedReceiverPin, "--transport-sha256", var guardedTransportPin] &&
    guardedSenderOperation is "provider-serve-guarded-subscription" or "provider-check-guarded-subscription" && OperatingSystem.IsMacOS())
    return await Confluxor.Worker.Inference.DedicatedSubscriptionNativeHost.RunGuardedAsync(senderService, senderRoute, guardedReceiverPin,
        guardedTransportPin, checkOnly: guardedSenderOperation == "provider-check-guarded-subscription");

if (args is ["provider-send", var senderDirectory])
{
    if (!OperatingSystem.IsWindows())
        return await Confluxor.Worker.Inference.DedicatedProviderSender.RunAsync(senderDirectory);
    Console.Error.WriteLine("The dedicated provider sender requires supported POSIX storage.");
    return 2;
}

if (args.Length > 0 && args[0] == "owner-revocations")
    return await OwnerRevocationActivation.Run(args[1..]);

if (args.Length > 0 && args[0] == "management-oidc-cutover")
{
    if (!OperatingSystem.IsWindows())
        return ManagedOidcCutover.Run(args[1..]);
    Console.Error.WriteLine("The managed OIDC coordinator requires supported POSIX storage.");
    return 2;
}

if (args.Length > 0 && args[0] == "workspace-names")
    return WorkspaceNameConfiguration.Run(args[1..]);

if (args.Length > 0 && args[0] == "installation-grants")
    return InstallationGrantActivation.Run(args[1..]);

if (args.Length > 0 && args[0] == "provider-credential-version")
    return Confluxor.Worker.Inference.ProviderCredentialVersion.Run(args[1..]);

if (args is ["ready"])
    return await ManagementReadinessProbe.RunAsync();

if (args.Length > 0 && args[0] == "archive-windows")
{
    if (OperatingSystem.IsWindows())
        return await Confluxor.Worker.Recovery.WindowsArchive.RunAsync(args[1..]);
    Console.Error.WriteLine("The Windows CMS archive adapter requires native Windows.");
    return 2;
}

if (args.Length > 0 && args[0] == "cutoff-windows")
{
    if (OperatingSystem.IsWindows())
        return await Confluxor.Worker.Recovery.WindowsRecoveryCutoff.RunAsync(args[1..]);
    Console.Error.WriteLine("The Windows recovery cutoff adapter requires native Windows.");
    return 2;
}

if (args is ["manage"])
{
    if (!WorkSourceConfiguration.SelectMacTlsBackend(Environment.GetEnvironmentVariable))
    {
        Console.Error.WriteLine("The work-source TLS backend selection requires a macOS compatible work-source configuration.");
        return 2;
    }
    return await ManagementHost.RunAsync();
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
return 0;
