"""Additive reference-Mac checks with exact executable and receipt contracts."""
import os
from pathlib import Path
import platform
import re
import subprocess
import tempfile
import sys

HOST_DIR = "tools/ConfluxorHost/tests"
V08 = "tests/independent/v08"
EXPORT_TLS = "tests/independent/engineering/test_cli_export_tls.py"
CLI_HELP = "tests/independent/cli-help/test_cli_help.py"
INGRESS_WINDOW = "tests/independent/native-ingress/test_connection_window.py"
OWNER_APPROVAL = "tests/independent/owner-approval/test_owner_approval.py"
EMERGENCY_STOP = "tests/independent/emergency-stop/test_emergency_stop.py"
SENDER_LISTS = "tests/independent/personal-sender/SenderListChecks/test_sender_lists.py"
STOP_PATH = "tests/independent/emergency-stop/test_stop_path.py"
OWNER_COMMANDS = "tests/independent/sender-setup/test_owner_commands.py"
SENDER_SETTINGS = "tests/independent/sender-setup/test_sender_settings.py"
SENDER_SETUP = "tests/independent/sender-setup/test_sender_setup.py"
# The Mac Host's side of the installed sender, with exact counts. Most of it needs macOS, so a run on Linux is no full result.
SENDER_HOST = {"route": 44, "database": 27, "start": 68}
SENDER_HOST_PATHS = {name: f"tests/independent/sender-setup/test_host_{name}.py" for name in SENDER_HOST}
# Registered manual checks. They need an input that no disposable fixture may supply,
# so each names that input instead of being an unattended suite.
STOPPED_PILOT = "Requires an authorized stopped pilot whose private history holds the exact run shape"
MANUAL = {
    "tests/independent/crypto/native-curl/test_timed_revocation_transfer.py":
        "Requires the exact built native curl bridge and its approved digest",
    "tests/independent/crypto/native-curl/test_connected_socket_transfer.py":
        "Requires macOS, the exact built native curl bridge and the exact OpenSSL, with their digests",
    "tests/independent/personal-sender/WholePath/test_whole_path.py":
        "Requires macOS, the exact built native curl bridge and the exact OpenSSL, with their digests",
    STOP_PATH: "Requires macOS, the exact built native curl bridge and the exact OpenSSL, with their digests",
    SENDER_LISTS: "Requires macOS, the exact built native curl bridge and the exact OpenSSL, with their digests",
    **{f"tests/independent/pilot/test_{name}_rebind.py": STOPPED_PILOT for name in (
        "blocked_run", "mixed_review", "resumable_run", "terminal_run", "uncertain_stage_run", "unresolved_run",
        "waiting_revision_run")},
}
LOCAL_VERIFIER = "mcr.microsoft.com/playwright@sha256:d25b33f3d4d72b7cdc149823ebe8ced8df5d9cd2ceb543cfc92e1bfac071d2e5"
POSTGRES_IMAGE = "postgres@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9"
PERSONAL_CATALOGUE = "native-personal-catalogue"
QUALIFICATION_REFRESH = "native-qualification-refresh"

HOST = {
    "CandidateExportOrigin": r"Candidate export origin: (4) passed, 0 failed, 0 skipped\.",
    "DockerBuildImageVolumes": r"Docker Build volume metadata: (3) passed, 0 failed, 0 skipped\.",
    "GeneratedStageModelEvidence": r"Generated stage model evidence: (6) passed, 0 failed, 0 skipped\.",
    "GitHubReconcileContinuation": r"PASS GitHub reconcile continuation \((9) checks\)",
    "ImportedBuildReview": r"PASS Imported reviewed Build \((12) checks\)",
    "ImportedCandidatePresentation": r"PASS Imported candidate presentation \((6) checks\)",
    "ImportedExportDeliveryFence": r"PASS Imported export delivery fence \((5) checks\)",
    "ImportedExportSettlement": r"PASS Imported export settlement \((10) checks\)",
    "ImportedReviewEvidence": r"PASS Imported review evidence \((13) checks\)",
    "ImportedSourceJourney": r"Imported source journey: (11) passed, 0 failed, 0 skipped\.",
    "ImportedWorkspaceRevision": r"PASS Imported workspace revision \((12) checks\)",
    "LocalCliVerifier": r"Local CLI verifier: five checks passed\.",
    "ManagedWorkSourceTlsProfile": r"PASS Managed work source TLS profile \((5) checks\)",
    "ManagementLoopbackHost": r"PASS explicit fixture host serves a route on a disposable loopback port",
    "PersonalBuildTransition": r"(12) personal Build transition checks passed\.",
    "PersonalWorkSourcesLaunchEnvironment": r"Two personal work-source environment checks passed\.",
    "RemoteBuildCli": r"PASS Remote Build CLI \((7) checks\)",
    "RemoteBuildExcerpt": r"PASS Remote Build excerpts \((17) checks\)",
    "RemoteCreationPath": r"Remote creation paths: (13) passed, 0 failed, 0 skipped\.",
    "RemoteWorkspaceProposal": r"PASS Remote workspace proposal \((16) checks\)",
    "RevisedImportedBuild": r"PASS Revised imported Build \((26) checks\)",
    "StagedSettlementFence": r"PASS Staged settlement fence \((13) checks\)",
}
# The guard's checks and their exact counts. Some checks need macOS access rules, so Linux has fewer.
CREDENTIAL_GUARD = {
    "front_door": ("front door", 59),
    "exit": ("exit", 51),
    "sign_in": ("sign-in", 57 if sys.platform == "darwin" else 56),
    "model_check": ("model check", 34),
    "new_sign_in": ("new sign-in", 89),
    "proof": ("proof", 103 if sys.platform == "darwin" else 99),
    "portal": ("portal", 82),
    "revocation_lists": ("revocation lists", 20),
}
# The installer's checks run in parts, and each part prints its own count. The setup is a macOS program.
SENDER_SETUP_PARTS = {
    "simulated": 187, "setup-interrupted": 5, "removal-interrupted": 4, "finish": 200, "lists": 190,
    "finish-failure": 2, "finish-power-failure-before": 2, "finish-power-failure-after": 2,
    "removal-failure": 2, "removal-power-failure-before": 2, "removal-power-failure-after": 2, "real-macos": 68,
    "real-lists": 78,
}
HOST_POSTGRES = {"ImportedCandidatePresentation", "ImportedExportDeliveryFence", "ImportedSourceJourney"}
HOST_DOCKER = {"DockerBuildImageVolumes", "LocalCliVerifier"}
HOST_MAC = {"DockerBuildImageVolumes", "ImportedSourceJourney", "ManagedWorkSourceTlsProfile", "ManagementLoopbackHost"}
# These classes are the authored entry points. Module-wide discovery can include inherited sibling workloads.
JOURNEYS = {
    "final_metered_graph": (("FinalFirstPass", "FinalRevision"), 2),
    "held_computation_record": (("HeldComputationRecord",), 1),
    "held_review_export": (("HeldReviewExport", "HeldRevisionExport"), 2),
    "imported_build_successor_safety": (("ImportedBuildSuccessorSafety",), 1),
    "imported_issue_isolation": (("ImportedIssueIsolation",), 3),
    "imported_issue_text_limit": (("ImportedIssueTextLimit",), 2),
    "imported_reviewed_build": (("ImportedReviewedBuild",), 1),
    "legacy_review_installed_journey": (("LegacyReviewInstalledJourney", "PersonalLegacyReviewInstalledJourney",
                                         "PersonalNativeUnsentReviewInstalledJourney",
                                         "PersonalClosedExpiredUnsentReviewInstalledJourney",
                                         "PersonalSlowReviewInstalledJourney",
                                         "PersonalSlowPumpReviewInstalledJourney"), 6),
    "mixed_imported_funding": (("MixedImportedBuild", "FirstPassImportedBuild"), 2),
    "pending_metered_graph": (("PendingGraph",), 1),
    "personal_build_inflight_authority": (("AuthorAnsweredAt40", "NewLaunchAt31", "RouteWithdrawnInFlight",
                                           "CatalogueExpiredInFlight", "CatalogueRenewedInFlight", "TypedCatalogueRenewal",
                                           "TypedReviewPublicationRecovery", "TypedNativeS7Build",
                                           "TypedNativeOversizedAuthor", "TypedNativeComposite",
                                           "TypedNativeLongAuthor", "TypedNativeUnsentAuthorBlocks",
                                           "TypedNativeCarriedAuthor", "TypedNativeUncertainRevision",
                                           "TypedNativeLaterRoundRecovery", "TypedNativeLapsedRound",
                                           "TypedNativeExhaustedRevisions", "TypedNativeFailedChecks",
                                           "TypedNativeFailedChecksExhausted", "TypedNativeRenewedListener",
                                           "TypedNativeLapsedVerification", "TypedNativeUnsentReview",
                                           "TypedNativeInputBlockedRound", "TypedNativeRetiredOutput",
                                           "TypedNativeCompactRevisions", "TypedNativeCompactExhausted",
                                           "TypedNativeContinuedRun", "TypedNativeCheckedCandidates",
                                           "TypedNativeOpenFindings", "TypedNativeOpenErrors",
                                           "TypedNativeContinuedDamaged", "TypedNativeCompactLapsedRound",
                                           "TypedNativeSectionedRevision"), 34),
    "personal_subscription_generation": (("ManagedPersonalFirstPass",), 1),
    "personal_subscription_workflow": (("PersonalFirstPass", "PersonalRevision", "PersonalDenial"), 3),
    "qualified_imported_funding": (("FundedImportedBuild", "DurableFundedImportedBuild", "DurableReviewerRecovery",
                                     "DurableAuthorRevisionRecovery", "DurableReviewRevisionRecovery",
                                     "DurableNativeDraftRecovery", "DurableStageRenewalRefusal",
                                     "DurableBuildOutputRejection", "DurableSourceCaptureRecovery",
                                     "DurableRepeatedAuthorRecovery", "DurableVerificationFailure",
                                     "LegacyBuildProgress", "DurableDraftEffectRefusal"), 25),
    "qualified_imported_runtime": (("QualifiedImportedRuntime",), 1),
    "qualified_imported_stage": (("QualifiedImportedStage",), 3),
    "remote_candidate_export": (("RemoteCandidateExport",), 1),
}
NATIVE_DATABASE = {"imported_reviewed_build", "remote_candidate_export"}
STAGE_CONTRACT = "qualified_imported_stage"
GUARD_PATHS = {name: f"tests/independent/credential-guard/test_{name}.py" for name in CREDENTIAL_GUARD}
PYTHON_PATHS = (EXPORT_TLS, CLI_HELP, INGRESS_WINDOW, OWNER_APPROVAL, EMERGENCY_STOP, OWNER_COMMANDS, SENDER_SETTINGS, SENDER_SETUP,
                *SENDER_HOST_PATHS.values(), *GUARD_PATHS.values(), *MANUAL, *(f"{V08}/test_{name}.py" for name in JOURNEYS))


def inventory(suite, python):
    for name, summary in HOST.items():
        postgres, docker = name in HOST_POSTGRES, name in HOST_DOCKER
        tools = ("dotnet",)
        if postgres:
            tools += ("openssl",)
        if name in {"ImportedSourceJourney", "RemoteCreationPath"}:
            tools += ("git",)
        if docker:
            tools += ("docker",)
        yield suite("native-host-" + name, python + ["scripts/platform/v1-reference-probe.py", name],
                    {"checks": summary}, "local integration" if postgres or docker or name in HOST_MAC else "offline",
                    tools, "cases" if "(" in summary else "executable scenarios",
                    postgres=postgres)
    yield suite("v1-cli-export-tls", python + ["scripts/platform/v1-reference-probe.py", "cli-export-tls"],
                {"checks": r"Pinned CLI export TLS: (5) passed, 0 failed, 0 skipped\."},
                "local integration", ("dotnet", "openssl"))
    yield suite("v1-cli-help", python + ["scripts/platform/v1-reference-probe.py", "cli-help"],
                {"checks": r"Offline CLI help: (103) passed, 0 failed, 0 skipped\."}, "offline", ("dotnet",))
    yield suite("v1-native-ingress-window", python + [INGRESS_WINDOW, "."],
                {"checks": r"PASS: ingress connection window bound is 41\.\.910 s; (7) cases"},
                "local integration", ("xcrun",))
    for name, (title, count) in CREDENTIAL_GUARD.items():
        yield suite("v1-credential-guard-" + name.replace("_", "-"), python + [GUARD_PATHS[name]],
                    {"checks": rf"Credential guard {title}: ({count}) passed, 0 failed, 0 skipped\."}, "offline", ("dotnet",))
    yield suite("v1-owner-approval", python + [OWNER_APPROVAL],
                {"unittest": r"Ran (19) tests in [0-9.]+s", "result": "OK"},
                "local integration", ("swiftc", "openssl"), "unittest cases")
    yield suite("v1-emergency-stop", python + [EMERGENCY_STOP],
                {"checks": r"Emergency stop: (40) passed, 0 failed, 0 skipped\."}, "offline", ("dotnet",))
    yield suite("v1-owner-commands", python + [OWNER_COMMANDS],
                {"checks": r"Owner commands: (32) passed, 0 failed\."}, "offline", ("dotnet",))
    # With the exact built HTTPS library it has five more checks. That run is manual, so the library is left out here.
    yield suite("v1-sender-settings", ["env", "-u", "CONFLUXOR_HTTPS_LIBRARY", *python, SENDER_SETTINGS],
                {"checks": r"Sender settings: (37) passed, 0 failed\."}, "local integration", ("dotnet", "env"))
    yield suite("v1-sender-setup", python + [SENDER_SETUP],
                {part: rf"Sender setup, {part}: ({count}) passed, 0 failed\." for part, count in SENDER_SETUP_PARTS.items()},
                "local integration", ("dotnet", "cc"))
    for name, count in SENDER_HOST.items():
        yield suite("v1-sender-host-" + name, python + [SENDER_HOST_PATHS[name]],
                    {"checks": rf"Host {name}: ({count}) passed, 0 failed, 0 skipped\."}, "local integration", ("dotnet",))
    yield suite(PERSONAL_CATALOGUE, python + ["scripts/platform/v1-reference-probe.py", PERSONAL_CATALOGUE],
                {"checks": r"Personal catalogue: (60) passed, 0 failed, 0 skipped\."},
                "local integration", ("dotnet",))
    yield suite(QUALIFICATION_REFRESH, python + ["scripts/platform/v1-reference-probe.py", QUALIFICATION_REFRESH],
                {"checks": r"Qualification refresh: (18) passed, 0 failed, 0 skipped\."},
                "local integration", ("dotnet",))
    for name, (classes, bodies) in JOURNEYS.items():
        tools = ("dotnet",) if name == STAGE_CONTRACT else ("dotnet", "git", "openssl", "docker")
        if name not in {*NATIVE_DATABASE, STAGE_CONTRACT}:
            tools += ("psql",)
        command = python + ["scripts/platform/v06-focused-suite.py", V08, f"test_{name}.py", *classes]
        if name == "personal_build_inflight_authority":
            command = ["env", "-u", "INFLIGHT_EXPECT", "-u", "INFLIGHT_TRACE_DIR", *command]
            tools += ("env",)
        yield suite("v08-" + name.replace("_", "-"), command, {},
                    "offline" if name == STAGE_CONTRACT else "local integration", tools, "test bodies",
                    postgres=name in NATIVE_DATABASE, expected_test_bodies=bodies)


def docker_configuration():
    socket = Path(os.environ.get("CONFLUXOR_V08_DOCKER_SOCKET", str(Path.home() / ".docker/run/docker.sock")))
    if not socket.is_absolute() or not socket.is_socket():
        raise ValueError("Requires an existing explicitly selected local Docker socket")
    return socket


def docker_cli(config, *arguments):
    return subprocess.check_output(["docker", "--config", str(config), "--host",
                                    "unix://" + str(docker_configuration()), *arguments],
                                   text=True, timeout=25, stderr=subprocess.DEVNULL).strip()


def missing_prerequisite(selector):
    if (selector.startswith("v1-credential-guard-") or selector in {"v1-emergency-stop", "v1-owner-commands"}) and os.name != "posix":
        return "Requires POSIX private storage"
    if (selector in {"v1-owner-approval", "v1-sender-settings", "v1-sender-setup"} or selector.startswith("v1-sender-host-")) and \
            (sys.platform, platform.machine()) != ("darwin", "arm64"):
        return "Requires macOS on Apple Silicon"
    if (selector in {PERSONAL_CATALOGUE, QUALIFICATION_REFRESH, "v1-native-ingress-window"} or selector.removeprefix("native-host-") in HOST_MAC) and \
            sys.platform != "darwin":
        return "Requires the macOS native fixture"
    journey = selector.removeprefix("v08-").replace("-", "_")
    qualified = selector.startswith("v08-") and journey in JOURNEYS and journey not in {*NATIVE_DATABASE, STAGE_CONTRACT}
    if qualified:
        if (sys.platform, platform.machine()) != ("darwin", "arm64"):
            return "Requires the macOS ARM64 qualified runtime fixture"
        try:
            custody = Path(os.environ["CONFLUXOR_QUALIFIED_FIXTURE_CUSTODY"]).resolve(strict=True)
            if not custody.is_dir() or custody.stat().st_mode & 0o077 or custody.stat().st_uid != os.getuid():
                return "Requires owner-private qualified fixture custody"
        except (KeyError, OSError):
            return "Requires owner-private qualified fixture custody"
    docker_host = selector.startswith("native-host-") and selector.removeprefix("native-host-") in HOST_DOCKER
    if qualified or docker_host or selector.startswith("v08-") and journey in NATIVE_DATABASE:
        images = (LOCAL_VERIFIER, POSTGRES_IMAGE) if qualified or selector == "native-host-DockerBuildImageVolumes" else (LOCAL_VERIFIER,)
        if selector == "native-host-LocalCliVerifier":
            image = os.environ.get("CONFLUXOR_TEST_CLI_VERIFIER_IMAGE", "")
            if not re.fullmatch(r"sha256:[0-9a-f]{64}", image):
                return "Requires a locally prepared, exact-source CLI verifier image"
            images = (image,)
        try:
            with tempfile.TemporaryDirectory(prefix="confluxor-docker-preflight-") as directory:
                config = Path(directory)
                if docker_cli(config, "info", "--format", "{{.OSType}}") != "linux":
                    return "Requires an existing local Linux Docker engine"
                for image in images:
                    docker_cli(config, "image", "inspect", "--format", "{{.Id}}", image)
        except (ValueError, OSError, subprocess.SubprocessError):
            return "Requires an available local Docker socket and cached pinned fixture images"
    return ""
