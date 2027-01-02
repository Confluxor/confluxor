#!/usr/bin/env python3
"""Local V1 regression inventory. Detailed child-process output stays under diagnostics."""
import argparse
from contextlib import ExitStack
from dataclasses import dataclass, replace
import hashlib
import json
import os
from os import getenv
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from typing import Optional

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import browser_tools
import v1_reference_extensions
import postgres_fixture

PYTHON = [sys.executable, "-I", "-B"]
CASES = r"([1-9][0-9]*) passed, 0 failed, 0 skipped\."
LINUX_P2_ACL_SKIP = "P2 SKIP MountedBackendRejectsMacAclGrants (platform-specific case)"
WINDOWS_G_QUEUE_SKIP = "SKIP queue lifecycle on Windows: no verified private state directory adapter"
WINDOWS_P2_SKIPS = tuple(
    f"P2 SKIP {name} (platform-specific case)"
    for name in (
        "MountedBackendReadsOnlySyntheticCredentialForSelectedPurpose",
        "MountedBackendRejectsSymlinkAtAnyPathComponent",
        "MountedBackendRejectsUnexpectedPermissionsAndFiles",
        "MountedBackendRejectsMacAclGrants",
        "MountedBackendRejectsInvalidOrOversizedContentWithoutDisclosure",
    )
)
MACOS_PRIVATE_GIT_SCRATCH = {
    "integrated-workspace-delegation-native",
    "v09-managed-work-source-transport",
    "portable-T05DraftPublisher",
    "portable-T05ExactApproval",
    "tests-independent-clients-test_t06_journey",
    "tests-independent-pilot-test_operational_controls",
    "sdk-Workflows",
}
PROJECTS = ("Context ManagedTools Management MemberCredits Observability Persistence "
            "Providers.Codex Routing RuntimeTelemetry WorkSources Workflows").split()
PORTABLE = ("CoreApiIdentity CoreClarification CoreScheduledExecution CoreStepInput MilestoneB "
            "MilestoneBDatabase MilestoneBDispatch MilestoneC MilestoneG MilestoneP2 T01Identity "
            "T01Membership T05BuildReview T05DraftPublisher T05ExactApproval").split()
ENGINEERING_CUSTODY = "tests/independent/governance/test_engineering_custody.py"
SESSION_BACKUP_REF = "tests/independent/governance/test_session_backup_ref.py"
PY_SOURCES = """governance/tests/test_first_version_owner_signoff.py
tests/independent/clients/test_cli.py
tests/independent/clients/test_t06_journey.py
tests/independent/clients/test_t06_server.py
tests/independent/clients/test_team_portal.py
tests/independent/crypto/test_inventory.py
tests/independent/crypto/test_gateway_transport.py
tests/independent/engineering/test_installed_runtime.py
tests/independent/engineering/test_qualified_tls.py
tests/independent/engineering/test_v06_clients_postgresql.py
tests/independent/engineering/test_v06_pilot_postgresql.py
tests/independent/engineering/test_v06_governance_effect_postgresql.py
tests/independent/engineering/test_v06_governance_cancellation_postgresql.py
tests/independent/engineering/test_v06_policy_attribution_postgresql.py
tests/independent/engineering/test_v06_membership_attribution_postgresql.py
tests/independent/engineering/test_v06_operator_attribution_postgresql.py
tests/independent/engineering/test_v06_refusal_receipt_postgresql.py
tests/independent/engineering/test_v06_deployment_source_attribution_postgresql.py
tests/independent/engineering/test_v06_clarification_credit_attribution_postgresql.py
tests/independent/engineering/test_v06_approval_prerequisite_attribution_postgresql.py
tests/independent/engineering/test_v06_dispatch_preparation_attribution_postgresql.py
tests/independent/engineering/test_v06_adapter_refusals_postgresql.py
tests/independent/engineering/test_v06_draft_attribution_postgresql.py
tests/independent/engineering/test_v06_effect_attribution_postgresql.py
tests/independent/engineering/test_v06_invocation_attribution_postgresql.py
tests/independent/identity/test_issuer_lifecycle.py
tests/independent/identity/test_idp_issuer_scope_mapping.py
tests/independent/governance/test_browser_tools.py
tests/independent/governance/test_development_profile.py
tests/independent/governance/test_integrity.py
tests/independent/governance/test_trusted_gate_targets.py
tests/independent/governance/test_milestone_branch.py
tests/independent/governance/test_postgres_fixture.py
tests/independent/governance/test_regression_runner.py
tests/independent/governance/test_native_closure.py
tests/independent/governance/test_verification_receipts.py
tests/independent/governance/test_scheduling_growth.py
tests/independent/governance/test_v05_native_receipt.py
tests/independent/persistence/test_b_postgresql.py
tests/independent/persistence/test_t05_postgresql.py
tests/independent/persistence/test_v05_checkout_postgresql.py
tests/independent/persistence/test_v05_crash_postgresql.py
tests/independent/persistence/test_v06_governance_postgresql.py
tests/independent/persistence/test_v06_governance_archive_postgresql.py
tests/independent/persistence/test_v06_governance_attribution_postgresql.py
tests/independent/persistence/test_v06_invocation_boundaries_postgresql.py
tests/independent/persistence/test_v06_guardrail_postgresql.py
tests/independent/persistence/test_v06_transport_postgresql.py
tests/independent/pilot/test_issue_revision.py
tests/independent/pilot/test_operational_controls.py
tests/independent/pilot/test_pilot_plan.py
tests/independent/pilot/test_staged_runtime_install.py
tests/independent/pilot/test_t07_postgresql.py
tests/independent/pilot/test_v06_archive.py
tests/independent/pilot/test_v09_archive_output.py
tests/independent/pilot/test_governance_custody.py
tests/independent/pilot/test_archive_recipient_rotation.py
tests/independent/pilot/test_v06_archive_postgresql.py
tests/independent/portable/test_runner_source_preservation.py
tests/independent/portable/test_schema_contract.py
tests/independent/publication/test_t05_boundaries.py
tests/independent/release/test_release_evidence.py
tests/independent/reporting/clients/test_reporting_clients.py
tests/independent/reporting/core/test_outcomes.py
tests/independent/reporting/postgres/test_reporting_postgresql.py
tests/independent/reporting/server/test_reporting_server.py
tests/independent/crypto/installed-envoy/test_preflight.py
tests/independent/governance/work-source-invocation/test_native.py
tests/independent/governance/reporting-read-authority/test_native.py
tests/independent/installation-incidents/test_native.py
tests/independent/governance/work-source-invocation/test_loopback_tls.py
tests/independent/governance/work-source-invocation/test_hybrid_loopback.py
tests/independent/governance/work-source-invocation/test_native_hybrid.py
tests/independent/provider-registration/test_native.py
tests/independent/governance/clarification-authority/test_native.py
tests/independent/governance/clarification-backlog-delivery/test_native.py
tests/independent/workspace-names/test_native.py
tests/independent/global-funding-ceilings/test_native.py
tests/independent/recovery/postgres-login-cutover/test_cutover.py
tests/independent/recovery/postgres-login-cutover/test_external_stage.py
tests/independent/recovery/postgres-login-cutover/test_checkout_lease.py
tests/independent/serialization/test_t05_serialization.py""".splitlines()
# Each entry specifies exact test bodies, executables and disposable PostgreSQL use.
V06_FOCUSED_PYTHON = {
    "tests/independent/pilot/v06_cms_rotation_resume.py": (3, ('openssl',), False),
    "tests/independent/deployment/v06_docker_ownership.py": (13, ('dotnet',), False),
    "tests/independent/deployment/v06_drain_poll_failure.py": (2, ('dotnet',), False),
    "tests/independent/platform/v06_guest_effect_receipts.py": (3, (), False),
    "tests/independent/persistence/v06_commit_authority_postgresql.py": (3, ('dotnet', 'openssl'), True),
    "tests/independent/engineering/v06_publication_commit_ack_postgresql.py": (2, ('dotnet', 'git', 'openssl'), True),
    "tests/independent/containers/launcher_receipt_isolation.py": (1, (), False),
    "tests/independent/engineering/v06_joined_pilot_refusals_postgresql.py": (1, ("dotnet", "git", "openssl", "node"), True),
    "tests/independent/engineering/v06_prepaid_https_postgresql.py": (1, ("dotnet", "git", "openssl"), True),
    "tests/independent/engineering/v06_prepaid_https_observer.py": (2, ("dotnet", "git", "openssl"), True),
    "tests/independent/persistence/v06_guardrail_revocation_postgresql.py": (1, ("dotnet",), True),
    "tests/independent/persistence/v06_guardrail_authority_postgresql.py": (2, ("dotnet",), True),
    "tests/independent/pilot/archive_key_links.py": (1, ("openssl",), False),
}
# Retain the V07 fixtures for explicit selection without reopening V07 or
# changing historical and cumulative witness membership.
V07_INSTALLERS = "tests/independent/distribution/test_installers.py"
V07_GUARDRAIL_HISTORY = "tests/independent/persistence/test_v07_guardrail_history_postgresql.py"
V07_PYTHON = (V07_INSTALLERS, V07_GUARDRAIL_HISTORY)
V08_JOURNEYS = "tests/independent/v08/test_execution_journeys.py"
V08_REGISTRATION = "tests/independent/v08/test_registration.py"
V07_PACKAGE_TOOLS = ("pkgbuild", "productbuild", "pkgutil", "dpkg-deb")
V06_CLARIFICATION = "tests/independent/engineering-clarification/V06ClarificationCapacity.csproj"
BROWSERS = ["tests/independent/clients/PortalBrowserChecks.mjs",
            "tests/independent/reporting/clients/ReportingPortalBrowserChecks.mjs"]


@dataclass
class Suite:
    name: str
    command: list
    # Each expression must occur exactly once. One capture is its positive count.
    summaries: dict
    kind: str = "offline"
    tools: tuple = ()
    unit: str = "cases"
    prerequisite: str = ""
    postgres: bool = False
    expected_test_bodies: Optional[int] = None
    postgres_fixture_count: int = 1
    withdrawal: str = ""


def uses_browser(suite):
    return suite.name.startswith("browser-") or suite.name in {"v08-admission", "tests-independent-engineering-test_v06_clients_postgresql",
        "tests-independent-engineering-test_v06_pilot_postgresql",
        "tests-independent-engineering-test_v06_governance_effect_postgresql",
        "tests-independent-engineering-test_v06_draft_attribution_postgresql",
        "tests-independent-engineering-test_v06_effect_attribution_postgresql",
        "tests-independent-engineering-v06_joined_pilot_refusals_postgresql"}


def check_registration(glob, expected):
    actual = {p.relative_to(ROOT).as_posix() for p in ROOT.glob(glob)}
    if actual != set(expected):
        raise ValueError(f"{glob}: registration differs: {sorted(actual ^ set(expected))}")


def inventory():
    projects = {name: f"tests/Confluxor.{name}.Tests/Confluxor.{name}.Tests.csproj" for name in PROJECTS}
    check_registration("tests/Confluxor.*.Tests/*.csproj", projects.values())
    check_registration("tools/ConfluxorHost/tests/*Checks.cs",
                       [f"tools/ConfluxorHost/tests/{n}Checks.cs" for n in (*PORTABLE, *v1_reference_extensions.HOST)])
    for root in ("governance/tests", "tests/independent"):
        check_registration(root + "/**/test_*.py",
                           [p for p in (*PY_SOURCES, *V07_PYTHON, V08_JOURNEYS, V08_REGISTRATION, ENGINEERING_CUSTODY,
                                        SESSION_BACKUP_REF, *v1_reference_extensions.PYTHON_PATHS) if p.startswith(root)])
    check_registration("tests/independent/**/*BrowserChecks.mjs", BROWSERS)
    for file in (*V06_FOCUSED_PYTHON, V06_CLARIFICATION):
        if not (ROOT / file).is_file():
            raise ValueError(f"Missing registered V06 fixture: {file}")
    yield Suite("solution-and-db-scripts", ["bash", "scripts/verify-milestone-offline.sh"], {
        "Application": "Application offline tests: " + CASES, "Persistence": "Persistence offline tests: " + CASES,
        "Context": "Context tests: " + CASES, "ManagedTools": "Managed tool tests: " + CASES,
        "Routing": r"Passed: ([1-9][0-9]*); Failed: 0; Skipped: 0",
        "database scripts": "PostgreSQL script tests: " + CASES}, tools=("dotnet","bash","awk","git"))
    for name, summary in {
        "Management": r"PASS failed persistence denies admission and readiness",
        "Observability": CASES, "RuntimeTelemetry": CASES,
        **{name: f"PASS {name} scenarios completed" for name in ("MemberCredits","WorkSources","Workflows")}
    }.items():
        yield Suite("sdk-"+name, ["dotnet","run","--project",projects[name],"-p:NuGetAudit=true","-p:NuGetAuditMode=all"],
                    {name:summary}, tools=("dotnet",), unit="cases" if name in ("Observability","RuntimeTelemetry") else "executable scenarios")
    yield Suite("portable-P", PYTHON+["scripts/check-portable.py","tests"],
                {"P":"Milestone P independent .NET tests: "+CASES}, tools=("dotnet",))
    for name in PORTABLE:
        source = name + "Checks"
        summary = {
            "MilestoneB": "Milestone B independent .NET tests: "+CASES,
            "MilestoneBDatabase": "Milestone B database checks: "+CASES+" Mode: offline\\.",
            "MilestoneBDispatch": "Milestone B dispatch checks: "+CASES,
            "MilestoneC": "Milestone C checks: "+CASES,
            "MilestoneG": "PASS failed persistence denies admission and readiness",
            "MilestoneP2": "Milestone P.2 independent .NET tests: "+CASES,
            "T05BuildReview": r"([1-9][0-9]*) review checks passed\.",
            "T05DraftPublisher": r"PASS draft publication scope, branch collision, cancellation, concurrent creation, lost response and closed PR recovery\.",
            "T05ExactApproval": r"PASS exact Git binding, reviewer, stale approval, unreviewed path, concurrent replay, and expired authority\.",
        }.get(name, f"PASS {source} scenario")
        summaries = {name:summary}
        if name == "MilestoneP2" and sys.platform == "linux":
            summaries = {
                name: r"Milestone P\.2 independent \.NET tests: (14) passed, 0 failed, 1 skipped\.",
                "expected_platform_skip": re.escape(LINUX_P2_ACL_SKIP),
            }
        if name == "MilestoneG" and sys.platform == "win32":
            # The existing fixture explicitly excludes its Unix queue adapter.
            # Still require its real credential-selection test and exact skip reason.
            summaries = {
                name: "PASS credential selection and grants",
                "expected_platform_skip": re.escape(WINDOWS_G_QUEUE_SKIP),
            }
        if name == "MilestoneP2" and sys.platform == "win32":
            summaries = {
                name: r"Milestone P\.2 independent \.NET tests: (10) passed, 0 failed, 5 skipped\.",
                **{f"expected_platform_skip_{index}": re.escape(line)
                   for index, line in enumerate(WINDOWS_P2_SKIPS)},
            }
        if name == "T05DraftPublisher" and os.name == "posix":
            for fmt in ("sha1","sha256"):
                summaries[fmt] = f"PASS {fmt} exact Git object transfer, source configuration isolation and rejection of an existing fast-forwardable ref\\."
        yield Suite("portable-"+name,PYTHON+["scripts/check-portable-p2.py",source],summaries,
                    tools=("dotnet","git"),unit="cases" if "(" in summary else "executable scenarios")
    # The two V05 native persistence modules share the registered fault/replay suite.
    # unittest opens and tears down each module's own disposable database fixture.
    v05_modules = {"tests/independent/persistence/test_v05_checkout_postgresql.py",
                   "tests/independent/persistence/test_v05_crash_postgresql.py"}
    v05_pattern = "test_v05_*_postgresql.py"
    check_registration("tests/independent/persistence/" + v05_pattern, v05_modules)
    for file in PY_SOURCES:
        if file == "tests/independent/pilot/test_v09_archive_output.py":
            path = Path(file)
            yield Suite(file.removesuffix(".py").replace("/", "-"),
                        PYTHON + ["-m", "unittest", "discover", "-v", "-s", path.parent.as_posix(), "-p", path.name],
                        {"unittest": r"Ran (1) test in [0-9.]+s", "result": "OK"},
                        unit="test bodies", prerequisite="" if os.name == "posix" and sys.version_info >= (3, 11)
                        else "Requires Python 3.11+ and POSIX executable scratch")
            continue
        if file == "tests/independent/persistence/test_v05_checkout_postgresql.py":
            continue  # Discovered together with the required crash journal below.
        if file == "tests/independent/crypto/installed-envoy/test_preflight.py":
            yield Suite("integrated-envoy-preflight", PYTHON + ["scripts/platform/v06-focused-suite.py", str(Path(file).parent), Path(file).name], {}, tools=("openssl",), unit="test bodies", expected_test_bodies=4)
            continue
        if file == "tests/independent/governance/work-source-invocation/test_loopback_tls.py":
            yield Suite("integrated-work-source-loopback-tls", PYTHON+["scripts/platform/v06-focused-suite.py",str(Path(file).parent),Path(file).name],
                        {}, tools=("dotnet","openssl"), unit="test bodies",expected_test_bodies=2)
            continue
        if file == "tests/independent/governance/work-source-invocation/test_hybrid_loopback.py":
            yield Suite("integrated-work-source-hybrid-loopback", ["bash", "-c",
                'test -n "${CONFLUXOR_HYBRID_CURL_LIBRARY:-}" && '
                'dotnet build -m:1 --nologo "$2/SourceInvocation.csproj" && '
                'exec "$1" -I -B "$2/test_hybrid_loopback.py" "$2/bin/Debug/net10.0/Confluxor.Workflows.Tests.dll" "$CONFLUXOR_HYBRID_CURL_LIBRARY"',
                "confluxor-strict-source", sys.executable, str(Path(file).parent)],
                {"checks":r"Strict typed source TLS checks: (8) passed, 0 failed, 0 skipped\."},
                tools=("bash","dotnet","openssl"), prerequisite="" if os.name=="posix" else "Requires POSIX source credential custody")
            continue
        if file == "tests/independent/governance/work-source-invocation/test_native_hybrid.py":
            yield Suite("integrated-work-source-hybrid-native", PYTHON + ["scripts/platform/v06-focused-suite.py",
                str(Path(file).parent), Path(file).name], {}, "local integration", ("dotnet","openssl"), "test bodies",
                prerequisite="" if os.name=="posix" else "Requires POSIX source credential custody", postgres=True,
                expected_test_bodies=2)
            continue
        if file == "tests/independent/provider-registration/test_native.py":
            yield Suite("integrated-provider-registration-native", PYTHON + ["scripts/platform/v06-focused-suite.py",
                str(Path(file).parent), Path(file).name], {}, "local integration", ("dotnet",), "test bodies",
                postgres=True, expected_test_bodies=2)
            continue
        if file in ('tests/independent/governance/work-source-invocation/test_native.py','tests/independent/governance/reporting-read-authority/test_native.py','tests/independent/installation-incidents/test_native.py',"tests/independent/governance/clarification-backlog-delivery/test_native.py","tests/independent/governance/clarification-authority/test_native.py","tests/independent/global-funding-ceilings/test_native.py","tests/independent/workspace-names/test_native.py"):
            yield Suite("integrated-"+Path(file).parent.name+"-native", PYTHON + ["scripts/platform/v06-focused-suite.py",
                str(Path(file).parent), Path(file).name], {}, "local integration", ("dotnet",), "test bodies",
                postgres=True, expected_test_bodies=2)
            continue
        if file.startswith("tests/independent/recovery/postgres-login-cutover/"):
            bodies = {"test_cutover.py": 9, "test_external_stage.py": 6, "test_checkout_lease.py": 2}[Path(file).name]
            yield Suite(file.removesuffix(".py").replace("/", "-"), PYTHON + ["scripts/platform/v06-focused-suite.py",
                        str(Path(file).parent), Path(file).name], {}, unit="test bodies", expected_test_bodies=bodies,
                        prerequisite="" if os.name == "posix" else "Requires POSIX login cutover adapter")
            continue
        if file == "tests/independent/pilot/test_staged_runtime_install.py":
            yield Suite(file.removesuffix(".py").replace("/", "-"), PYTHON + ["scripts/platform/v06-focused-suite.py",
                        str(Path(file).parent), Path(file).name], {}, unit="test bodies", expected_test_bodies=10,
                        prerequisite="" if os.name == "posix" else "Requires POSIX release custody and file locks")
            continue
        pattern = v05_pattern if file in v05_modules else Path(file).name
        tools = ("dotnet", "git") if "independent" in file else ("git",)
        if "clients" in file or file.endswith("/test_browser_tools.py"): tools += ("node",)
        if file.endswith(("/test_issuer_lifecycle.py", "/test_gateway_transport.py")): tools += ("openssl",)
        database = "postgresql.py" in file or "engineering/test_installed" in file
        if "independent/engineering/" in file: tools += ("openssl",)
        if file.endswith(("/test_t07_postgresql.py", "/test_v06_archive_postgresql.py")): tools += ("pg_dump","pg_restore")
        if file.endswith(("/test_v06_transport_postgresql.py", "/test_v06_archive_postgresql.py", "/test_v06_archive.py", "/test_archive_recipient_rotation.py")): tools += ("openssl",)
        if file.endswith("/test_postgres_fixture.py"): tools = ()
        runner = ["scripts/run-postgres-tests.py"] if database else ["-m", "unittest"]
        yield Suite(file.removesuffix(".py").replace("/", "-"),
                    PYTHON+runner+["discover","-v","-s",str(Path(file).parent),"-p",pattern],
                    {"unittest":r"Ran ([1-9][0-9]*) tests? in [0-9.]+s","result":"OK"},
                    "local integration" if database or "engineering/test_qualified_tls" in file or "clients" in file or "server" in file else "offline",
                    tools,"unittest cases (includes wrappers)", postgres=database)
    for file, (bodies, tools, database) in V06_FOCUSED_PYTHON.items():
        path = Path(file)
        prerequisite = ""
        if os.name != "posix" and path.stem in (
                "launcher_receipt_isolation", "archive_key_links", "v06_cms_rotation_resume",
                "v06_docker_ownership", "v06_guest_effect_receipts"):
            prerequisite = "Requires POSIX filesystem custody semantics"
        # The observer loader runs two classes, each with its own fixture lifecycle.
        fixture_count = 2 if path.stem == "v06_prepaid_https_observer" else 1
        yield Suite(file.removesuffix(".py").replace("/", "-"),
                    PYTHON + ["scripts/platform/v06-focused-suite.py", path.parent.as_posix(), path.name],
                    {}, "local integration" if database else "offline", tools, "test bodies",
                    prerequisite=prerequisite, postgres=database, expected_test_bodies=bodies,
                    postgres_fixture_count=fixture_count)
    yield Suite("v06-clarification-capacity", ["dotnet", "run", "--project", V06_CLARIFICATION,
                "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"],
                {name: f"clarification-http invariant={name} expected={status} observed={status}"
                 for name, status in (("wrong-revision", 404), ("wrong-version", 409),
                                      ("missing-local-verifier-capacity", 202),
                                      ("local-verifier-capacity-present", 204))},
                tools=("dotnet",), unit="HTTP status assertions")
    for i,file in enumerate(BROWSERS):
        yield Suite("browser-"+Path(file).stem, ["node",file],
                    {"rendered": ("Reporting" if i else "Portal")+" browser checks: "+CASES},
                    "local integration",("node",),"browser checks")
    yield Suite("v06-managed-tool-governance", ["dotnet", "run", "--project",
                "tests/independent/governance/ManagedToolGovernance/ManagedToolGovernance.csproj"],
                {"managed-tool": r"Managed tool governance: (3) checks passed\."}, tools=("dotnet",))
    yield Suite("v06-owner-guardrails", ["dotnet", "run", "--project",
                "tests/independent/governance/OwnerGuardrails/OwnerGuardrails.csproj"],
                {"identity": "PASS signed owner authentication, audience and privilege separation",
                 "foundations": "PASS foundational-rule denials and unknown-rule denial",
                 "audit": "PASS current revocation and durable denial handoff",
                 "admission": "PASS engineering denial precedes scheduling and propagates mandatory audit failure"}, tools=("dotnet",),
                unit="executable scenarios")
    for suffix, project, marker in (
        ("effect-recheck", "governance/effect-recheck/EffectRecheck.csproj",
         r"V06 effect-time identity: (4) passed, 0 failed, 0 skipped\."),
        ("effect-authority", "governance/V06EffectAuthority/V06EffectAuthority.csproj",
         r"Effect authority: (4) passed, 0 failed, 0 skipped\."),
        ("engineering-drain", "deployment/engineering-drain/EngineeringDrainChecks.csproj",
         r"Engineering drain: (2) passed, 0 failed, 0 skipped\."),
    ):
        yield Suite("v06-" + suffix, ["dotnet", "run", "--project", "tests/independent/" + project,
                    "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"],
                    {suffix: marker}, tools=("dotnet",))
    yield Suite("v06-recovered-membership", ["dotnet", "run", "--project",
                "tests/independent/recovery/V06MembershipAuthority/V06MembershipAuthority.csproj",
                "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"],
                {"replay": r"Removal, workspace isolation and exact replay passed\.",
                 "denial": r"Missing workspace, stale history, invalid authority, cutoff and duplicate denied\."},
                tools=("dotnet",), unit="scenario groups")
    for mode, count in (("provider", 10), ("branch", 8), ("scratch", 7), ("docker", 8)):
        yield Suite("v06-execution-recovery-" + mode, ["dotnet", "run", "--project",
                    "tests/independent/execution-recovery/ExecutionRecoveryChecks.csproj",
                    "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"] + ([] if mode == "provider" else ["--", mode]),
                    {mode: rf"({count}) passed, 0 failed, 0 skipped\."}, tools=("dotnet", "git"),
                    prerequisite="Requires POSIX filesystem custody semantics"
                        if os.name != "posix" and mode in ("scratch", "docker") else "")
    yield Suite("engineering-poll-discovery", ["dotnet", "run", "--project",
                "tests/independent/engineering-poll/PollChecks.csproj"], {"discovery": CASES}, tools=("dotnet",))
    yield Suite("v04-qualified-runtime-probe", PYTHON+["benchmarks/observability_profile_probe.py"],
                {"profiles": r"Four paired qualified workflow profiles passed\."}, "local integration",
                ("dotnet","git","openssl"), unit="paired synthetic profiles")
    yield Suite("v04-paired-runtime", PYTHON+["benchmarks/observability_runtime.py", "--both-orders", "--idle-seconds", "60", "--runs", "100"],
                {"targets": r"Paired observability targets passed\."}, "local integration",
                ("dotnet","git","openssl","ps"), unit="paired workload", postgres=True)
    yield Suite("v04-1-scheduling-growth", PYTHON+["benchmarks/scheduling_growth.py"],
                {"growth": r"Scheduling growth gate: 4 history sizes, 2 workspaces and 2 process configurations passed\."},
                "local integration", ("dotnet","git","ps"), unit="growth gate", postgres=True)
    yield Suite("v05-financial-recovery", ["dotnet", "run", "--project",
                "tests/independent/recovery/RecoveryChecks.csproj", "-p:NuGetAudit=true", "-p:NuGetAuditMode=all",
                "--", "self-test"],
                {"recovery": r"PASS competing tenants, uncertain exposure, reconciled debit and fenced settlement replay"},
                tools=("dotnet",), unit="accounting and recovery scenario")
    apple_reference = (sys.platform == "darwin" and platform.machine() == "arm64"
                       and int(platform.mac_ver()[0].split(".")[0]) >= 27)
    yield Suite("native-apple-foundation-models", PYTHON+["scripts/verify_apple_model.py"],
                {"native": "Apple Foundation Models offline checks: "+CASES}, "platform-specific",
                ("xcrun", "xcode-select", "sw_vers"), prerequisite="" if apple_reference else "Requires macOS 27+ arm64")
    posix_final = "" if sys.platform in ("darwin", "linux") else "Requires native POSIX fixture storage"
    yield Suite("v06-final-strict-components", ["dotnet", "run", "--project",
                "tests/independent/crypto/StrictTransport/StrictTransportChecks.csproj", "-c", "Release"],
                {"checks": r"Strict transport, epoch and eligibility checks: (28) passed, 0 failed, 0 skipped\."},
                tools=("dotnet",), prerequisite=posix_final)
    yield Suite("v06-final-archive-set", PYTHON + ["tests/independent/recovery/archive-set/check.py"],
                {"checks": r"Archive set checks: (24) passed, 0 failed, 0 skipped\."},
                tools=("openssl",), prerequisite=posix_final)
    yield Suite("v06-final-credential-epoch", PYTHON + ["tests/independent/recovery/credential-epoch/check.py"],
                {"checks": r"Credential epoch checks: (10) passed, 0 failed, 0 skipped\."},
                prerequisite=posix_final)
    yield Suite("v06-final-operation-exception-native", PYTHON +
                ["scripts/platform/v06-focused-suite.py", "tests/independent/crypto/StrictTransport", "exception-native.py"],
                {}, "local integration", ("dotnet",), "test bodies",
                prerequisite=posix_final, postgres=True, expected_test_bodies=2)

    # Additional private integration suites. All original workload declarations remain registered.
    yield Suite("frontend-v061-static", ["bash","frontend/portal/verify-frontend.sh","--profile","fast"],
                {"Frontend deterministic cases": r"Frontend acceptance deterministic cases: ([1-9][0-9]*) passed, 0 failed, 0 skipped\."},
                tools=("bash","git","node","npm","python3"), unit="cases")
    yield Suite("integrated-reporting-mutation-receipts-reportingmutationreceipts", ["dotnet","run","-c","Release","--project","tests/independent/reporting/mutation-receipts/ReportingMutationReceipts.csproj"],
                {"checks":r"Report mutation receipt checks: (13) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-workspace-provider-delegations-workspaceproviderdelegationchecks", ["dotnet","run","-c","Release","--project","tests/independent/workspace-provider-delegations/WorkspaceProviderDelegationChecks.csproj"],
                {"checks":r"Workspace provider delegation checks: (14) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-governance-reporting-read-authority-reportingreadauthority", ["dotnet","run","-c","Release","--project","tests/independent/governance/reporting-read-authority/ReportingReadAuthority.csproj"],
                {"checks":r"Reporting read authority: (8) passed\."}, tools=("dotnet",))
    yield Suite("integrated-governance-work-source-invocation-sourceinvocation", ["dotnet","run","-c","Release","--project","tests/independent/governance/work-source-invocation/SourceInvocation.csproj"],
                {"checks":r"Work source invocation checks: (12) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-installation-incidents-incidents", ["dotnet","run","-c","Release","--project","tests/independent/installation-incidents/Incidents.csproj"],
                {"checks":r"Installation incident checks: (14) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-governance-clarification-backlog-delivery-workspacereads", ["dotnet","run","-c","Release","--project","tests/independent/governance/clarification-backlog-delivery/WorkspaceReads.csproj"],
                {"checks":r"Clarification and backlog delivery checks: (18) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-team-workspace-creation-teamworkspacecreationchecks", ["dotnet","run","-c","Release","--project","tests/independent/team-workspace-creation/TeamWorkspaceCreationChecks.csproj"],
                {"checks":r"Team workspace HTTP and CLI checks: (10) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-governance-runtime-reader-runtimereaderchecks", ["dotnet","run","-c","Release","--project","tests/independent/governance/runtime-reader/RuntimeReaderChecks.csproj"],
                {"checks":r"Runtime machine reader checks: (11) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-governance-diagnostic-queue-epoch-diagnosticqueueepoch", ["dotnet","run","-c","Release","--project","tests/independent/governance/diagnostic-queue-epoch/DiagnosticQueueEpoch.csproj"],
                {"checks":r"Diagnostic queue epoch checks: (8) passed, 0 failed, 0 skipped\."}, tools=("dotnet",), prerequisite=posix_final)
    yield Suite("integrated-governance-diagnostic-telemetry-epoch-telemetryepoch", ["dotnet","run","-c","Release","--project","tests/independent/governance/diagnostic-telemetry-epoch/TelemetryEpoch.csproj"],
                {"checks":r"Diagnostic telemetry epoch checks: (6) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-installation-read-epoch-installationreadepochchecks", ["dotnet","run","-c","Release","--project","tests/independent/installation-read-epoch/InstallationReadEpochChecks.csproj"],
                {"checks":r"Installation read epoch checks: (5) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-provider-configuration-providerconfiguration", ["dotnet","run","-c","Release","--project","tests/independent/provider-configuration/ProviderConfiguration.csproj"],
                {"checks":r"Provider configuration checks: (17) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-provider-dispatch-handoff-providerdispatchhandoff", ["dotnet","run","-c","Release","--project","tests/independent/provider-dispatch-handoff/ProviderDispatchHandoff.csproj"],
                {"checks":r"(8) passed, 0 failed, 0 skipped\.?$"}, tools=("dotnet",))
    yield Suite("integrated-governance-operational-freshness-freshness", ["dotnet","run","-c","Release","--project","tests/independent/governance/operational-freshness/Freshness.csproj"],
                {"checks":r"Operational freshness checks: (11) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-personal-provider-evidence-providerevidencechecks", ["dotnet","run","-c","Release","--project","tests/independent/personal-provider-evidence/ProviderEvidenceChecks.csproj"],
                {"checks":r"Personal provider evidence HTTP/CLI: (18) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-workspace-provider-policy-workspaceproviderpolicy", ["dotnet","run","-c","Release","--project","tests/independent/workspace-provider-policy/WorkspaceProviderPolicy.csproj"],
                {"checks":r"Workspace provider checks: (25) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-governance-foundational-projection-foundational", ["dotnet","run","-c","Release","--project","tests/independent/governance/foundational-projection/Foundational.csproj"],
                {"checks":r"Foundational projection checks: (16) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-governance-clarification-authority-clarification", ["dotnet","run","-c","Release","--project","tests/independent/governance/clarification-authority/Clarification.csproj"],
                {"checks":r"Clarification authority checks: (25) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-self-identity-disclosure-selfidentitydisclosurechecks", ["dotnet","run","-c","Release","--project","tests/independent/self-identity-disclosure/SelfIdentityDisclosureChecks.csproj"],
                {"checks":r"Verification result: (9) passed, 0 failed, 0 skipped"}, tools=("dotnet",))
    yield Suite("integrated-installation-trust-trust", ["dotnet","run","-c","Release","--project","tests/independent/installation-trust/Trust.csproj"],
                {"checks":r"Installation trust checks: (19) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-installation-queue-queue", ["dotnet","run","-c","Release","--project","tests/independent/installation-queue/Queue.csproj"],
                {"checks":r"Installation queue checks: (13) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-installation-infrastructure-infrastructure", ["dotnet","run","-c","Release","--project","tests/independent/installation-infrastructure/Infrastructure.csproj"],
                {"checks":r"Infrastructure checks: (16) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-runtime-history-history", ["dotnet","run","-c","Release","--project","tests/independent/runtime-history/History.csproj"],
                {"checks":r"Runtime history checks: (17) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-billing-receipts-billing", ["dotnet","run","-c","Release","--project","tests/independent/billing-receipts/Billing.csproj"],
                {"checks":r"Billing receipt checks: (23) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-credential-references-credentialreferences", ["dotnet","run","-c","Release","--project","tests/independent/credential-references/CredentialReferences.csproj"],
                {"checks":r"Credential reference checks: (26) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-model-discovery-discovery", ["dotnet","run","-c","Release","--project","tests/independent/model-discovery/Discovery.csproj"],
                {"checks":r"Model discovery checks: (20) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-personal-governance-governance", ["dotnet","run","-c","Release","--project","tests/independent/personal-governance/Governance.csproj"],
                {"checks":r"Personal governance HTTP: (16) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-workspace-names-workspacenames", ["dotnet","run","-c","Release","--project","tests/independent/workspace-names/WorkspaceNames.csproj"],
                {"checks":r"Workspace name checks: (33) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-managed-stop-policy-managedstoppolicy", ["dotnet","run","-c","Release","--project","tests/independent/managed-stop-policy/ManagedStopPolicy.csproj"],
                {"checks":r"Managed stop-policy checks: (23) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-engineering-generations-engineeringgenerations", ["dotnet","run","-c","Release","--project","tests/independent/engineering-generations/EngineeringGenerations.csproj"],
                {"checks":r"Engineering generation checks: (26) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-global-funding-ceilings-globalfunding", ["dotnet","run","-c","Release","--project","tests/independent/global-funding-ceilings/GlobalFunding.csproj"],
                {"checks":r"Global funding checks: (28) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-recovery-epoch-mounts-epochmounts", ["dotnet","run","-c","Release","--project","tests/independent/recovery/epoch-mounts/EpochMounts.csproj"],
                {"checks":r"Credential mount checks: (21) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-installation-reads-installationreads", ["dotnet","run","-c","Release","--project","tests/independent/installation-reads/InstallationReads.csproj"],
                {"checks":r"Installation reads: (34) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-installation-stop-policy-plan-planchecks", ["dotnet","run","-c","Release","--project","tests/independent/installation-stop-policy-plan/PlanChecks.csproj"],
                {"checks":r"Stop policy plan checks: (26) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-session-directory-sessiondirectorychecks", ["dotnet","run","-c","Release","--project","tests/independent/session-directory/SessionDirectoryChecks.csproj"],
                {"checks":r"Session directory: (56) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-governance-reconciliation-decisions-reconciliationdecisions", ["dotnet","run","-c","Release","--project","tests/independent/governance/reconciliation-decisions/ReconciliationDecisions.csproj"],
                {"checks":r"Passed (10) reconciliation decision checks\."}, tools=("dotnet",))
    yield Suite("integrated-governance-source-decisions-sourcedecisions", ["dotnet","run","-c","Release","--project","tests/independent/governance/source-decisions/SourceDecisions.csproj"],
                {"checks":r"Passed (7) delegated source checks\."}, tools=("dotnet",))
    yield Suite("integrated-governance-operational-disclosure-operationaldisclosurechecks", ["dotnet","run","-c","Release","--project","tests/independent/governance/operational-disclosure/OperationalDisclosureChecks.csproj","--","--incident-scopes"],
                {"checks":r"Passed (20) operational disclosure checks\."}, tools=("dotnet",))
    yield Suite("integrated-recovery-ingress-epoch-ingressepoch", ["dotnet","run","-c","Release","--project","tests/independent/recovery/ingress-epoch/IngressEpoch.csproj"],
                {"checks":r"Ingress epoch checks: (11) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-recovery-provider-epoch-providerepoch", ["dotnet","run","-c","Release","--project","tests/independent/recovery/provider-epoch/ProviderEpoch.csproj"],
                {"checks":r"Provider custody checks: (16) passed, 0 failed, 0 skipped\."}, tools=("dotnet",), prerequisite=posix_final)
    yield Suite("integrated-recovery-postgres-login-cutover-reference-reference", ["dotnet","run","-c","Release","--project","tests/independent/recovery/postgres-login-cutover/reference/Reference.csproj"],
                {"checks":r"Public PostgreSQL login reference: (9) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-owner-bootstrap", ["dotnet","run","-c","Release","--project",
                "tests/independent/personal-bootstrap/management/Management.csproj"], {
                    'filesystem-only activation cannot report success': '^PASS\\ filesystem\\-only\\ activation\\ cannot\\ report\\ success$',
                    'identical retry reconciles first owner fence': '^PASS\\ identical\\ retry\\ reconciles\\ first\\ owner\\ fence$',
                    'active owner claim lease serializes activation': '^PASS\\ active\\ owner\\ claim\\ lease\\ serializes\\ activation$',
                    'separate process cannot acquire withdrawal while claim holds authority': '^PASS\\ separate\\ process\\ cannot\\ acquire\\ withdrawal\\ while\\ claim\\ holds\\ authority$',
                    'separate process obtains withdrawal authority after release': '^PASS\\ separate\\ process\\ obtains\\ withdrawal\\ authority\\ after\\ release$',
                    'owner status concealed for missing token': '^PASS\\ owner\\ status\\ concealed\\ for\\ missing\\ token$',
                    'owner status concealed for missing authentication time': '^PASS\\ owner\\ status\\ concealed\\ for\\ missing\\ authentication\\ time$',
                    'owner status concealed for stale authentication time': '^PASS\\ owner\\ status\\ concealed\\ for\\ stale\\ authentication\\ time$',
                    'owner status concealed for other human principal': '^PASS\\ owner\\ status\\ concealed\\ for\\ other\\ human\\ principal$',
                    'owner status concealed for service principal': '^PASS\\ owner\\ status\\ concealed\\ for\\ service\\ principal$',
                    'owner status concealed for ordinary audience': '^PASS\\ owner\\ status\\ concealed\\ for\\ ordinary\\ audience$',
                    'owner status concealed for ordinary client': '^PASS\\ owner\\ status\\ concealed\\ for\\ ordinary\\ client$',
                    'owner status concealed for ordinary authentication context': '^PASS\\ owner\\ status\\ concealed\\ for\\ ordinary\\ authentication\\ context$',
                    'owner status concealed for unrelated elevated scope': '^PASS\\ owner\\ status\\ concealed\\ for\\ unrelated\\ elevated\\ scope$',
                    'initial refusals are journaled before response': '^PASS\\ initial\\ refusals\\ are\\ journaled\\ before\\ response$',
                    'unclaimed state belongs to exact owner': '^PASS\\ unclaimed\\ state\\ belongs\\ to\\ exact\\ owner$',
                    'bootstrap status delivery seals exact returned bytes': '^PASS\\ bootstrap\\ status\\ delivery\\ seals\\ exact\\ returned\\ bytes$',
                    'final owner withdrawal conceals prepared status': '^PASS\\ final\\ owner\\ withdrawal\\ conceals\\ prepared\\ status$',
                    'obsolete host receipt cannot disclose scope': '^PASS\\ obsolete\\ host\\ receipt\\ cannot\\ disclose\\ scope$',
                    'owner mismatch refused before claim': '^PASS\\ owner\\ mismatch\\ refused\\ before\\ claim$',
                    'invalid command has no effect for missing fields': '^PASS\\ invalid\\ command\\ has\\ no\\ effect\\ for\\ missing\\ fields$',
                    'invalid command has no effect for empty operation ID': '^PASS\\ invalid\\ command\\ has\\ no\\ effect\\ for\\ empty\\ operation\\ ID$',
                    'invalid command has no effect for leading whitespace in name': '^PASS\\ invalid\\ command\\ has\\ no\\ effect\\ for\\ leading\\ whitespace\\ in\\ name$',
                    'invalid command has no effect for control character in name': '^PASS\\ invalid\\ command\\ has\\ no\\ effect\\ for\\ control\\ character\\ in\\ name$',
                    'invalid command has no effect for unknown field': '^PASS\\ invalid\\ command\\ has\\ no\\ effect\\ for\\ unknown\\ field$',
                    'stale CAS refuses first claim': '^PASS\\ stale\\ CAS\\ refuses\\ first\\ claim$',
                    'declarative installation hidden by default': '^PASS\\ declarative\\ installation\\ hidden\\ by\\ default$',
                    'existing tenant not adopted': '^PASS\\ existing\\ tenant\\ not\\ adopted$',
                    'competing claims elect exactly one owner workspace': '^PASS\\ competing\\ claims\\ elect\\ exactly\\ one\\ owner\\ workspace$',
                    'claim delivery seals exact returned bytes': '^PASS\\ claim\\ delivery\\ seals\\ exact\\ returned\\ bytes$',
                    'same request has exact stable workspace and receipt': '^PASS\\ same\\ request\\ has\\ exact\\ stable\\ workspace\\ and\\ receipt$',
                    'same operation cannot change name': '^PASS\\ same\\ operation\\ cannot\\ change\\ name$',
                    'owner status bound to original receipt': '^PASS\\ owner\\ status\\ bound\\ to\\ original\\ receipt$',
                    'CLI resolves canonical GET route': '^PASS\\ CLI\\ resolves\\ canonical\\ GET\\ route$',
                    'workspace-less CLI reads current Worker status': '^PASS\\ workspace\\-less\\ CLI\\ reads\\ current\\ Worker\\ status$',
                    'CLI resolves canonical POST route': '^PASS\\ CLI\\ resolves\\ canonical\\ POST\\ route$',
                    'workspace-less CLI replays the same signed claim': '^PASS\\ workspace\\-less\\ CLI\\ replays\\ the\\ same\\ signed\\ claim$',
                    'withdrawn membership conceals receipt': '^PASS\\ withdrawn\\ membership\\ conceals\\ receipt$',
                    'withdrawn membership cannot reuse receipt': '^PASS\\ withdrawn\\ membership\\ cannot\\ reuse\\ receipt$',
                    'directory exposes active personal default and display name': '^PASS\\ directory\\ exposes\\ active\\ personal\\ default\\ and\\ display\\ name$',
                    'directory delivery seals exact returned bytes': '^PASS\\ directory\\ delivery\\ seals\\ exact\\ returned\\ bytes$',
                    'settings delivery seals exact returned bytes': '^PASS\\ settings\\ delivery\\ seals\\ exact\\ returned\\ bytes$',
                    'authority withdrawn at settings handoff suppresses all bytes': '^PASS\\ authority\\ withdrawn\\ at\\ settings\\ handoff\\ suppresses\\ all\\ bytes$',
                    'settings reports actual display name, ownership and version': '^PASS\\ settings\\ reports\\ actual\\ display\\ name,\\ ownership\\ and\\ version$',
                    'wrong resource token cannot disclose directory': '^PASS\\ wrong\\ resource\\ token\\ cannot\\ disclose\\ directory$',
                    'no settings disclosure for other workspace': '^PASS\\ no\\ settings\\ disclosure\\ for\\ other\\ workspace$',
                    'directory withdrawal during lookup refuses stale page': '^PASS\\ directory\\ withdrawal\\ during\\ lookup\\ refuses\\ stale\\ page$',
                    'denied directory conceals default pointer and content': '^PASS\\ denied\\ directory\\ conceals\\ default\\ pointer\\ and\\ content$',
                    'denied settings conceal private name': '^PASS\\ denied\\ settings\\ conceal\\ private\\ name$',
                    'uncertain database commit is not acknowledged': '^PASS\\ uncertain\\ database\\ commit\\ is\\ not\\ acknowledged$',
                    'acknowledged withdrawal has a distinct matching DB receipt': '^PASS\\ acknowledged\\ withdrawal\\ has\\ a\\ distinct\\ matching\\ DB\\ receipt$',
                    'issuer withdrawal conceals installation': '^PASS\\ issuer\\ withdrawal\\ conceals\\ installation$',
                    'staging cannot substitute a different revocation decision for the pinned bytes': '^PASS\\ staging\\ cannot\\ substitute\\ a\\ different\\ revocation\\ decision\\ for\\ the\\ pinned\\ bytes$',
                }, tools=("dotnet",), unit="named assertions")
    yield Suite("integrated-bounded-handoff", ["dotnet","run","-c","Release","--project",
                "tests/independent/personal-bootstrap/management/Management.csproj", '--', '--native-handoff'], {
                    'real loopback Kestrel receives exact sealed response': '^PASS\\ real\\ loopback\\ Kestrel\\ receives\\ exact\\ sealed\\ response$',
                    'complete multimegabyte historical response across bounded writes': '^PASS\\ complete\\ multimegabyte\\ historical\\ response\\ across\\ bounded\\ writes$',
                    'delayed acknowledgment keeps authority until bounded cancellation and hands over zero late bytes': '^PASS\\ delayed\\ acknowledgment\\ keeps\\ authority\\ until\\ bounded\\ cancellation\\ and\\ hands\\ over\\ zero\\ late\\ bytes$',
                    'identity withdrawal during asynchronous Start suppresses first payload': '^PASS\\ identity\\ withdrawal\\ during\\ asynchronous\\ Start\\ suppresses\\ first\\ payload$',
                    'withdrawal during first flush suppresses every following chunk': '^PASS\\ withdrawal\\ during\\ first\\ flush\\ suppresses\\ every\\ following\\ chunk$',
                    'database cancellation reaches blocked transport flush after exact pipe advance': '^PASS\\ database\\ cancellation\\ reaches\\ blocked\\ transport\\ flush\\ after\\ exact\\ pipe\\ advance$',
                }, tools=("dotnet",), unit="named assertions")
    yield Suite("integrated-current-members", ["dotnet","run","-c","Release","--project",
                "tests/independent/personal-bootstrap/management/Management.csproj", '--', '--member-projections'], {
                    'current membership seals bytes to the signed recipient': '^PASS\\ current\\ membership\\ seals\\ bytes\\ to\\ the\\ signed\\ recipient$',
                    'administrative member page seals rows cursor and limit': '^PASS\\ administrative\\ member\\ page\\ seals\\ rows\\ cursor\\ and\\ limit$',
                    'member directory requires separate administrative scope': '^PASS\\ member\\ directory\\ requires\\ separate\\ administrative\\ scope$',
                    'withdrawal before member directory handoff withholds every row': '^PASS\\ withdrawal\\ before\\ member\\ directory\\ handoff\\ withholds\\ every\\ row$',
                    'withdrawal before current membership handoff withholds revision': '^PASS\\ withdrawal\\ before\\ current\\ membership\\ handoff\\ withholds\\ revision$',
                    'foreign workspace has no administrative page': '^PASS\\ foreign\\ workspace\\ has\\ no\\ administrative\\ page$',
                }, tools=("dotnet",), unit="named assertions")
    yield Suite("integrated-complete-history", ["dotnet","run","-c","Release","--project",
                "tests/independent/personal-bootstrap/management/Management.csproj", '--', '--member-history'], {
                    'administrative membership history seals every event and recipient': '^PASS\\ administrative\\ membership\\ history\\ seals\\ every\\ event\\ and\\ recipient$',
                    'withdrawn administrator cannot receive prepared membership history': '^PASS\\ withdrawn\\ administrator\\ cannot\\ receive\\ prepared\\ membership\\ history$',
                    'changed membership history is withheld for refresh': '^PASS\\ changed\\ membership\\ history\\ is\\ withheld\\ for\\ refresh$',
                    'ordinary read scope cannot obtain membership history': '^PASS\\ ordinary\\ read\\ scope\\ cannot\\ obtain\\ membership\\ history$',
                    'foreign membership history remains concealed': '^PASS\\ foreign\\ membership\\ history\\ remains\\ concealed$',
                }, tools=("dotnet",), unit="named assertions")
    yield Suite("integrated-posix-identity-custody", ["dotnet","run","-c","Release","--project","tests/independent/recovery/identity-custody/IdentityCustody.csproj"],
                {"custody":r"POSIX identity custody checks: (8) passed, 0 failed, 0 skipped\."},tools=("dotnet",),prerequisite="" if os.name=="posix" else "POSIX identity declaration custody")
    yield Suite("integrated-versioned-ingress", ["dotnet","run","-c","Release","--project",
                "tests/independent/recovery/ingress-epoch/IngressEpoch.csproj","--","--versions"],
                {"checks":r"Ingress epoch checks: (18) passed, 0 failed, 0 skipped\."},tools=("dotnet",))
    yield Suite("integrated-git-https-peer", PYTHON + ["tests/independent/crypto/GitSshTransport/classical_https.py"],
                {case:case+" passed" for case in ("classical","wrong-pin","wrong-name","wrong-root")},
                tools=("git","openssl"))
    yield Suite('integrated-personal-migrations', ["node",'tests/independent/personal-bootstrap/migrations.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE",""),'--member-pages'], {
                    'PASS member SQL legacy empty cursor': 'PASS\\ member\\ SQL\\ legacy\\ empty\\ cursor',
                    'PASS member SQL legacy limit and exact workspace': 'PASS\\ member\\ SQL\\ legacy\\ limit\\ and\\ exact\\ workspace',
                    'PASS member SQL legacy latest disabled revision': 'PASS\\ member\\ SQL\\ legacy\\ latest\\ disabled\\ revision',
                    'PASS member SQL legacy exclusive cursor': 'PASS\\ member\\ SQL\\ legacy\\ exclusive\\ cursor',
                    'PASS member SQL legacy newly inserted principal changes same page': 'PASS\\ member\\ SQL\\ legacy\\ newly\\ inserted\\ principal\\ changes\\ same\\ page',
                    'PASS member SQL legacy same principal changed since preparation': 'PASS\\ member\\ SQL\\ legacy\\ same\\ principal\\ changed\\ since\\ preparation',
                    'PASS member SQL legacy exhausted page': 'PASS\\ member\\ SQL\\ legacy\\ exhausted\\ page',
                    'legacy personal workspace SQL and physical snapshot: 30 checks passed.': 'legacy\\ personal\\ workspace\\ SQL\\ and\\ physical\\ snapshot:\\ (30)\\ checks\\ passed\\.',
                    'PASS member SQL portable empty cursor': 'PASS\\ member\\ SQL\\ portable\\ empty\\ cursor',
                    'PASS member SQL portable limit and exact workspace': 'PASS\\ member\\ SQL\\ portable\\ limit\\ and\\ exact\\ workspace',
                    'PASS member SQL portable latest disabled revision': 'PASS\\ member\\ SQL\\ portable\\ latest\\ disabled\\ revision',
                    'PASS member SQL portable exclusive cursor': 'PASS\\ member\\ SQL\\ portable\\ exclusive\\ cursor',
                    'PASS member SQL portable newly inserted principal changes same page': 'PASS\\ member\\ SQL\\ portable\\ newly\\ inserted\\ principal\\ changes\\ same\\ page',
                    'PASS member SQL portable same principal changed since preparation': 'PASS\\ member\\ SQL\\ portable\\ same\\ principal\\ changed\\ since\\ preparation',
                    'PASS member SQL portable exhausted page': 'PASS\\ member\\ SQL\\ portable\\ exhausted\\ page',
                    'portable personal workspace SQL and physical snapshot: 39 checks passed.': 'portable\\ personal\\ workspace\\ SQL\\ and\\ physical\\ snapshot:\\ (39)\\ checks\\ passed\\.',
                }, tools=("node",), unit="SQL assertions")
    yield Suite('integrated-run-history-sql', ["node",'tests/independent/governance/engineering-disclosure/run-history-sql.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE","")], {
                    'PASS scoped run history returns six ordered metadata fields and retains null historical actor': 'PASS\\ scoped\\ run\\ history\\ returns\\ six\\ ordered\\ metadata\\ fields\\ and\\ retains\\ null\\ historical\\ actor',
                    'PASS indexed history checkpoint is independent of 10000 other jobs and unrelated appends': 'PASS\\ indexed\\ history\\ checkpoint\\ is\\ independent\\ of\\ 10000\\ other\\ jobs\\ and\\ unrelated\\ appends',
                    'PASS same-run append changes the exact history checkpoint used at handoff': 'PASS\\ same\\-run\\ append\\ changes\\ the\\ exact\\ history\\ checkpoint\\ used\\ at\\ handoff',
                    'PASS a 12000-event run stops at one unpaged overflow sentinel and seeks its final hundred rows without scanning preceding history': 'PASS\\ a\\ 12000\\-event\\ run\\ stops\\ at\\ one\\ unpaged\\ overflow\\ sentinel\\ and\\ seeks\\ its\\ final\\ hundred\\ rows\\ without\\ scanning\\ preceding\\ history',
                    'PASS oversized revision returns only its refusal marker and byte count before entering application memory': 'PASS\\ oversized\\ revision\\ returns\\ only\\ its\\ refusal\\ marker\\ and\\ byte\\ count\\ before\\ entering\\ application\\ memory',
                }, tools=("node",), unit="SQL assertions")
    yield Suite('integrated-membership-history-sql', ["node",'tests/independent/personal-bootstrap/migrations.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE",""),'--member-history'], {
                    'PASS membership history legacy empty scoped history': 'PASS\\ membership\\ history\\ legacy\\ empty\\ scoped\\ history',
                    'PASS membership history legacy initial captured revision and event count': 'PASS\\ membership\\ history\\ legacy\\ initial\\ captured\\ revision\\ and\\ event\\ count',
                    'PASS membership history legacy unrelated changes require a new observation without changing the page': 'PASS\\ membership\\ history\\ legacy\\ unrelated\\ changes\\ require\\ a\\ new\\ observation\\ without\\ changing\\ the\\ page',
                    'PASS membership history legacy later workspace event invalidates prior complete history': 'PASS\\ membership\\ history\\ legacy\\ later\\ workspace\\ event\\ invalidates\\ prior\\ complete\\ history',
                    'legacy personal workspace SQL and physical snapshot: 30 checks passed.': 'legacy\\ personal\\ workspace\\ SQL\\ and\\ physical\\ snapshot:\\ (30)\\ checks\\ passed\\.',
                    'PASS membership history portable empty scoped history': 'PASS\\ membership\\ history\\ portable\\ empty\\ scoped\\ history',
                    'PASS membership history portable initial captured revision and event count': 'PASS\\ membership\\ history\\ portable\\ initial\\ captured\\ revision\\ and\\ event\\ count',
                    'PASS membership history portable unrelated changes require a new observation without changing the page': 'PASS\\ membership\\ history\\ portable\\ unrelated\\ changes\\ require\\ a\\ new\\ observation\\ without\\ changing\\ the\\ page',
                    'PASS membership history portable later workspace event invalidates prior complete history': 'PASS\\ membership\\ history\\ portable\\ later\\ workspace\\ event\\ invalidates\\ prior\\ complete\\ history',
                    'portable personal workspace SQL and physical snapshot: 39 checks passed.': 'portable\\ personal\\ workspace\\ SQL\\ and\\ physical\\ snapshot:\\ (39)\\ checks\\ passed\\.',
                }, tools=("node",), unit="SQL assertions")
    yield Suite('integrated-engineering-generation-sql', ["node",'tests/independent/engineering-generations/migrations.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE","")], {
                    '24 engineering generation persisted SQL checks: 10 passed.': '24\\ engineering\\ generation\\ persisted\\ SQL\\ checks:\\ (10)\\ passed\\.',
                    'portable.1024 engineering generation persisted SQL checks: 10 passed.': 'portable\\.1024\\ engineering\\ generation\\ persisted\\ SQL\\ checks:\\ (10)\\ passed\\.',
                }, tools=("node",), unit="SQL assertions")
    yield Suite('integrated-financial-cursor-sql', ["node",'tests/independent/global-funding-ceilings/migrations.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE","")], {
                    'legacy financial SQL and restart: 18 passed.': 'legacy\\ financial\\ SQL\\ and\\ restart:\\ (18)\\ passed\\.',
                    'portable financial SQL and restart: 18 passed.': 'portable\\ financial\\ SQL\\ and\\ restart:\\ (18)\\ passed\\.',
                }, tools=("node",), unit="SQL assertions")
    yield Suite('integrated-engineering-handoff', ['dotnet', 'run', '-c', 'Release', '--project', 'tests/independent/governance/engineering-disclosure/Disclosure.csproj'], {
                    'Analyze response body exactly matches authorized dispatch payload': 'PASS\\ Analyze\\ response\\ body\\ exactly\\ matches\\ authorized\\ dispatch\\ payload',
                    'Analyze token withdrawal at handoff suppresses private output': 'PASS\\ Analyze\\ token\\ withdrawal\\ at\\ handoff\\ suppresses\\ private\\ output',
                    'Analyze task authority withdrawn after immutable output staging': 'PASS\\ Analyze\\ task\\ authority\\ withdrawn\\ after\\ immutable\\ output\\ staging',
                    'Analyze foreign workspace, task and run cannot read the output artifact': 'PASS\\ Analyze\\ foreign\\ workspace,\\ task\\ and\\ run\\ cannot\\ read\\ the\\ output\\ artifact',
                    'Assist response body exactly matches authorized dispatch payload': 'PASS\\ Assist\\ response\\ body\\ exactly\\ matches\\ authorized\\ dispatch\\ payload',
                    'Assist token withdrawal at handoff suppresses private output': 'PASS\\ Assist\\ token\\ withdrawal\\ at\\ handoff\\ suppresses\\ private\\ output',
                    'Assist task authority withdrawn after immutable output staging': 'PASS\\ Assist\\ task\\ authority\\ withdrawn\\ after\\ immutable\\ output\\ staging',
                    'Assist foreign workspace, task and run cannot read the output artifact': 'PASS\\ Assist\\ foreign\\ workspace,\\ task\\ and\\ run\\ cannot\\ read\\ the\\ output\\ artifact',
                    'only authorized Analyze and Assist replies reached the body writer': 'PASS\\ only\\ authorized\\ Analyze\\ and\\ Assist\\ replies\\ reached\\ the\\ body\\ writer',
                }, unit="named assertions")
    yield Suite('integrated-otlp-header-and-payload', ['dotnet', 'run', '-c', 'Release', '--project', 'tests/independent/governance/telemetry-export/Export.csproj'], {
                    'coordinator cannot withdraw after the real bearer header and before receiver acknowledgment': 'PASS\\ coordinator\\ cannot\\ withdraw\\ after\\ the\\ real\\ bearer\\ header\\ and\\ before\\ receiver\\ acknowledgment',
                    'completed receiver acknowledgment releases the real rotation coordinator': 'PASS\\ completed\\ receiver\\ acknowledgment\\ releases\\ the\\ real\\ rotation\\ coordinator',
                    'exclusive withdrawal denies the next request before its headers or body reach the transport': 'PASS\\ exclusive\\ withdrawal\\ denies\\ the\\ next\\ request\\ before\\ its\\ headers\\ or\\ body\\ reach\\ the\\ transport',
                    'exact startup declaration is current': 'PASS\\ exact\\ startup\\ declaration\\ is\\ current',
                    'journal matches actual receiver bytes, destination and sequence': 'PASS\\ journal\\ matches\\ actual\\ receiver\\ bytes,\\ destination\\ and\\ sequence',
                    'bounded OTLP preserves HTTP representation': 'PASS\\ bounded\\ OTLP\\ preserves\\ HTTP\\ representation',
                    'lost cursor acknowledgment reuses identical OTLP business-event bytes': 'PASS\\ lost\\ cursor\\ acknowledgment\\ reuses\\ identical\\ OTLP\\ business\\-event\\ bytes',
                    'journal refusal precedes every receiver request': 'PASS\\ journal\\ refusal\\ precedes\\ every\\ receiver\\ request',
                    'declaration withdrawal at the HTTP content boundary withholds payload': 'PASS\\ declaration\\ withdrawal\\ at\\ the\\ HTTP\\ content\\ boundary\\ withholds\\ payload',
                    'restoring old bytes cannot revive a process after observed withdrawal': 'PASS\\ restoring\\ old\\ bytes\\ cannot\\ revive\\ a\\ process\\ after\\ observed\\ withdrawal',
                    'retired exporter records denial without transmission': 'PASS\\ retired\\ exporter\\ records\\ denial\\ without\\ transmission',
                    'stock composition requires durable export decisions': 'PASS\\ stock\\ composition\\ requires\\ durable\\ export\\ decisions',
                }, unit="named assertions")
    yield Suite('integrated-reconciliation-handoff', ['dotnet', 'run', '-c', 'Release', '--project', 'tests/independent/governance/reconciliation-disclosure/Disclosure.csproj'], {
                    'case page exact source-generated UTF-8 projection': 'PASS\\ case\\ page\\ exact\\ source\\-generated\\ UTF\\-8\\ projection',
                    'case page withdrawal after source read withholds every byte': 'PASS\\ case\\ page\\ withdrawal\\ after\\ source\\ read\\ withholds\\ every\\ byte',
                    'case page stale exact-resource projection yields conflict without body': 'PASS\\ case\\ page\\ stale\\ exact\\-resource\\ projection\\ yields\\ conflict\\ without\\ body',
                    'case page undisclosed foreign workspace': 'PASS\\ case\\ page\\ undisclosed\\ foreign\\ workspace',
                    'settlement replay exact source-generated UTF-8 projection': 'PASS\\ settlement\\ replay\\ exact\\ source\\-generated\\ UTF\\-8\\ projection',
                    'settlement replay withdrawal after source read withholds every byte': 'PASS\\ settlement\\ replay\\ withdrawal\\ after\\ source\\ read\\ withholds\\ every\\ byte',
                    'settlement replay stale exact-resource projection yields conflict without body': 'PASS\\ settlement\\ replay\\ stale\\ exact\\-resource\\ projection\\ yields\\ conflict\\ without\\ body',
                    'settlement replay undisclosed foreign workspace': 'PASS\\ settlement\\ replay\\ undisclosed\\ foreign\\ workspace',
                    'replay and repeated disclosure never repeat the settlement effect': 'PASS\\ replay\\ and\\ repeated\\ disclosure\\ never\\ repeat\\ the\\ settlement\\ effect',
                    'Kestrel case page survives identity recheck after headers start': 'PASS\\ Kestrel\\ case\\ page\\ survives\\ identity\\ recheck\\ after\\ headers\\ start',
                    'Kestrel terminal receipt survives identity recheck after headers start': 'PASS\\ Kestrel\\ terminal\\ receipt\\ survives\\ identity\\ recheck\\ after\\ headers\\ start',
                }, unit="named assertions")
    yield Suite('integrated-engineering-run-views', ['dotnet', 'run', '-c', 'Release', '--project', 'tests/independent/governance/engineering-disclosure/Disclosure.csproj', '--', '--run-views'], {
                    'detail delivers exact sealed JSON on the actual HTTP socket': 'PASS\\ detail\\ delivers\\ exact\\ sealed\\ JSON\\ on\\ the\\ actual\\ HTTP\\ socket',
                    'detail withholds a changed job or checkpoint after the initial read': 'PASS\\ detail\\ withholds\\ a\\ changed\\ job\\ or\\ checkpoint\\ after\\ the\\ initial\\ read',
                    'detail withholds private metadata after source authority withdrawal': 'PASS\\ detail\\ withholds\\ private\\ metadata\\ after\\ source\\ authority\\ withdrawal',
                    'history delivers exact sealed JSON on the actual HTTP socket': 'PASS\\ history\\ delivers\\ exact\\ sealed\\ JSON\\ on\\ the\\ actual\\ HTTP\\ socket',
                    'history withholds a changed job or checkpoint after the initial read': 'PASS\\ history\\ withholds\\ a\\ changed\\ job\\ or\\ checkpoint\\ after\\ the\\ initial\\ read',
                    'history withholds private metadata after source authority withdrawal': 'PASS\\ history\\ withholds\\ private\\ metadata\\ after\\ source\\ authority\\ withdrawal',
                    'stale detail retains its explicit stale marker': 'PASS\\ stale\\ detail\\ retains\\ its\\ explicit\\ stale\\ marker',
                    'stale source revision conceals prior run history': 'PASS\\ stale\\ source\\ revision\\ conceals\\ prior\\ run\\ history',
                    'unrelated workspace never opens an additional response': 'PASS\\ unrelated\\ workspace\\ never\\ opens\\ an\\ additional\\ response',
                    'paged history delivers only the selected authorized run': 'PASS\\ paged\\ history\\ delivers\\ only\\ the\\ selected\\ authorized\\ run',
                    'invalid and ambiguous history cursors are rejected': 'PASS\\ invalid\\ and\\ ambiguous\\ history\\ cursors\\ are\\ rejected',
                    'oversized legacy history receives an explicit capacity refusal with no truncated private array': 'PASS\\ oversized\\ legacy\\ history\\ receives\\ an\\ explicit\\ capacity\\ refusal\\ with\\ no\\ truncated\\ private\\ array',
                    'headless history selects the authorized workspace': 'PASS\\ headless\\ history\\ selects\\ the\\ authorized\\ workspace',
                    'CLI requests numeric history continuation through the same route': 'PASS\\ CLI\\ requests\\ numeric\\ history\\ continuation\\ through\\ the\\ same\\ route',
                    'CLI rejects negative and misplaced history cursors before transmission': 'PASS\\ CLI\\ rejects\\ negative\\ and\\ misplaced\\ history\\ cursors\\ before\\ transmission',
                }, unit="named assertions")
    yield Suite('integrated-engineering-presentations', ['dotnet', 'run', '-c', 'Release', '--project', 'tests/independent/governance/engineering-disclosure/Disclosure.csproj', '--', '--presentations'], {
                    'Graph binds the exact governed run and observed version': 'PASS\\ Graph\\ binds\\ the\\ exact\\ governed\\ run\\ and\\ observed\\ version',
                    'Graph denies foreign task, checkpoint and actor': 'PASS\\ Graph\\ denies\\ foreign\\ task,\\ checkpoint\\ and\\ actor',
                    'Candidate binds the exact governed run and observed version': 'PASS\\ Candidate\\ binds\\ the\\ exact\\ governed\\ run\\ and\\ observed\\ version',
                    'Candidate denies foreign task, checkpoint and actor': 'PASS\\ Candidate\\ denies\\ foreign\\ task,\\ checkpoint\\ and\\ actor',
                    'Candidate denies withdrawn or subsequently rejoined membership': 'PASS\\ Candidate\\ denies\\ withdrawn\\ or\\ subsequently\\ rejoined\\ membership',
                    'Candidate requires a terminal Build and a canonical accepted candidate': 'PASS\\ Candidate\\ requires\\ a\\ terminal\\ Build\\ and\\ a\\ canonical\\ accepted\\ candidate',
                    'Review binds the exact governed run and observed version': 'PASS\\ Review\\ binds\\ the\\ exact\\ governed\\ run\\ and\\ observed\\ version',
                    'Review denies foreign task, checkpoint and actor': 'PASS\\ Review\\ denies\\ foreign\\ task,\\ checkpoint\\ and\\ actor',
                    'Review denies withdrawn or subsequently rejoined membership': 'PASS\\ Review\\ denies\\ withdrawn\\ or\\ subsequently\\ rejoined\\ membership',
                    'Review requires a terminal Build and a canonical accepted candidate': 'PASS\\ Review\\ requires\\ a\\ terminal\\ Build\\ and\\ a\\ canonical\\ accepted\\ candidate',
                    'PublicationManifest binds the exact governed run and observed version': 'PASS\\ PublicationManifest\\ binds\\ the\\ exact\\ governed\\ run\\ and\\ observed\\ version',
                    'PublicationManifest denies foreign task, checkpoint and actor': 'PASS\\ PublicationManifest\\ denies\\ foreign\\ task,\\ checkpoint\\ and\\ actor',
                    'PublicationManifest denies withdrawn or subsequently rejoined membership': 'PASS\\ PublicationManifest\\ denies\\ withdrawn\\ or\\ subsequently\\ rejoined\\ membership',
                    'PublicationManifest requires a terminal Build and a canonical accepted candidate': 'PASS\\ PublicationManifest\\ requires\\ a\\ terminal\\ Build\\ and\\ a\\ canonical\\ accepted\\ candidate',
                    'a future contradictory observation caps the final grant before the later body chunk': 'PASS\\ a\\ future\\ contradictory\\ observation\\ caps\\ the\\ final\\ grant\\ before\\ the\\ later\\ body\\ chunk',
                    'the database source freshness deadline limits graph handoff independently of scheduler writes': 'PASS\\ the\\ database\\ source\\ freshness\\ deadline\\ limits\\ graph\\ handoff\\ independently\\ of\\ scheduler\\ writes',
                    'publication manifest re-evaluates prerequisite expiry and the original dispatched checkpoint': 'PASS\\ publication\\ manifest\\ re\\-evaluates\\ prerequisite\\ expiry\\ and\\ the\\ original\\ dispatched\\ checkpoint',
                    'real HTTP graph body matches the exact bytes admitted for the assigned run': 'PASS\\ real\\ HTTP\\ graph\\ body\\ matches\\ the\\ exact\\ bytes\\ admitted\\ for\\ the\\ assigned\\ run',
                    'graph changes between staging and final admission suppress the obsolete snapshot': 'PASS\\ graph\\ changes\\ between\\ staging\\ and\\ final\\ admission\\ suppress\\ the\\ obsolete\\ snapshot',
                    'assignment withdrawal before actual write prevents graph disclosure': 'PASS\\ assignment\\ withdrawal\\ before\\ actual\\ write\\ prevents\\ graph\\ disclosure',
                }, unit="named assertions")
    yield Suite('integrated-engineering-presentations-sql', ["node",'tests/independent/governance/engineering-disclosure/presentation-sql.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE","")], {
                    'scoped stage seek sees the sixth conflicting child using the work-reference index among 10000 unrelated jobs': 'PASS\\ scoped\\ stage\\ seek\\ sees\\ the\\ sixth\\ conflicting\\ child\\ using\\ the\\ work\\-reference\\ index\\ among\\ 10000\\ unrelated\\ jobs',
                    'the exact job returns only its latest checkpoint and excludes other jobs': 'PASS\\ the\\ exact\\ job\\ returns\\ only\\ its\\ latest\\ checkpoint\\ and\\ excludes\\ other\\ jobs',
                    'graph exposes latest chronological settlement while candidate exposes its unique confirmed evidence': 'PASS\\ graph\\ exposes\\ latest\\ chronological\\ settlement\\ while\\ candidate\\ exposes\\ its\\ unique\\ confirmed\\ evidence',
                    'duplicate terminal candidate evidence is observable for mandatory refusal': 'PASS\\ duplicate\\ terminal\\ candidate\\ evidence\\ is\\ observable\\ for\\ mandatory\\ refusal',
                }, unit="named assertions")
    yield Suite('integrated-personal-run-sql', ["node",'tests/independent/personal-governance/projection.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE","")], {
                    'exact tenant, run, task, actor and recipient including null-attribution, privileged and installation exclusion': 'PASS\\ exact\\ tenant,\\ run,\\ task,\\ actor\\ and\\ recipient\\ including\\ null\\-attribution,\\ privileged\\ and\\ installation\\ exclusion',
                    'ordered bounded pagination and exclusive cursor': 'PASS\\ ordered\\ bounded\\ pagination\\ and\\ exclusive\\ cursor',
                    'latest decision, including withholding superseded rows, and database watermark': 'PASS\\ latest\\ decision,\\ including\\ withholding\\ superseded\\ rows,\\ and\\ database\\ watermark',
                    'expired operational decision remains solely in separately held archival fixture': 'PASS\\ expired\\ operational\\ decision\\ remains\\ solely\\ in\\ separately\\ held\\ archival\\ fixture',
                    'PASS representative 10,000-event indexed query ': 'PASS\\ representative\\ 10,000\\-event\\ indexed\\ query\\ \\[.+\\]',
                    'exhausted candidate budget discloses neither partial rows nor a suppressed continuation': 'PASS\\ exhausted\\ candidate\\ budget\\ discloses\\ neither\\ partial\\ rows\\ nor\\ a\\ suppressed\\ continuation',
                }, unit="named assertions")
    yield Suite('integrated-retention-sql', ["node",'tests/independent/personal-governance/retention.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE","")], {
                    'legacy actual migrated archive trigger, hot-window expiry, independent retention and runtime custody': 'PASS\\ legacy\\ actual\\ migrated\\ archive\\ trigger,\\ hot\\-window\\ expiry,\\ independent\\ retention\\ and\\ runtime\\ custody',
                    'portable actual migrated archive trigger, hot-window expiry, independent retention and runtime custody': 'PASS\\ portable\\ actual\\ migrated\\ archive\\ trigger,\\ hot\\-window\\ expiry,\\ independent\\ retention\\ and\\ runtime\\ custody',
                }, unit="named assertions")
    yield Suite('integrated-reconciliation-sql', ["node",'tests/independent/governance/reconciliation-disclosure/sql.mjs',getenv("CONFLUXOR_TEST_PGLITE_MODULE","")], {
                    'case page requires exact registered workspace, membership-backed binding and ordered limit': 'PASS\\ case\\ page\\ requires\\ exact\\ registered\\ workspace,\\ membership\\-backed\\ binding\\ and\\ ordered\\ limit',
                    'newly admitted lower job invalidates a full earlier page': 'PASS\\ newly\\ admitted\\ lower\\ job\\ invalidates\\ a\\ full\\ earlier\\ page',
                    'independent case cursor remains exclusive': 'PASS\\ independent\\ case\\ cursor\\ remains\\ exclusive',
                    'case removal shifts page even when another former row survives': 'PASS\\ case\\ removal\\ shifts\\ page\\ even\\ when\\ another\\ former\\ row\\ survives',
                    'unrecorded receipt cannot release a terminal response': 'PASS\\ unrecorded\\ receipt\\ cannot\\ release\\ a\\ terminal\\ response',
                    'exact committed dispatch and original version permit the terminal receipt': 'PASS\\ exact\\ committed\\ dispatch\\ and\\ original\\ version\\ permit\\ the\\ terminal\\ receipt',
                    'terminal response withheld for foreign workspace': 'PASS\\ terminal\\ response\\ withheld\\ for\\ foreign\\ workspace',
                    'terminal response withheld for different job': 'PASS\\ terminal\\ response\\ withheld\\ for\\ different\\ job',
                    'terminal response withheld for different dispatch': 'PASS\\ terminal\\ response\\ withheld\\ for\\ different\\ dispatch',
                    'terminal response withheld for different state': 'PASS\\ terminal\\ response\\ withheld\\ for\\ different\\ state',
                    'terminal response withheld for different version': 'PASS\\ terminal\\ response\\ withheld\\ for\\ different\\ version',
                    'uncertain settlement cannot authorize receipt disclosure': 'PASS\\ uncertain\\ settlement\\ cannot\\ authorize\\ receipt\\ disclosure',
                }, unit="named assertions")
    yield Suite("integrated-management-tls-scoped", PYTHON + ['tests/independent/recovery/management-tls-cutover/run.py'], {"checks":'Management\\ TLS\\ cutover\\ checks\\ \\(production\\ lease\\ with\\ synthetic\\ TCP\\ listener\\):\\ (18) passed, 0 failed, 0 skipped\\.'}, tools=("dotnet","openssl"), prerequisite="" if os.name=="posix" else "POSIX direct listener custody")
    yield Suite("integrated-management-tls-stock", PYTHON + ['tests/independent/recovery/management-tls-cutover/run.py', '--full-worker'], {"checks":'Management\\ TLS\\ cutover\\ checks\\ \\(stock\\ Worker\\ HTTPS\\):\\ (21) passed, 0 failed, 0 skipped\\.'}, tools=("dotnet","openssl"), prerequisite="" if os.name=="posix" else "POSIX direct listener custody")
    yield Suite("integrated-legacy-dashboard-refusal", ["dotnet","run","-c","Release","--project","tests/independent/governance/operational-disclosure/OperationalDisclosureChecks.csproj","--","--legacy-dashboard"],
                {"checks":r"Legacy dashboard checks: (2) passed, 0 failed, 0 skipped\."}, tools=("dotnet",))
    yield Suite("integrated-personal-provider-sql", ["node","tests/independent/personal-provider-evidence/projection.mjs",getenv("CONFLUXOR_TEST_PGLITE_MODULE","")],
                {"projection":r"Personal provider evidence PostgreSQL 17[0-9]{4}: (32) passed, 0 failed, 0 skipped\."},tools=("node",))
    yield Suite("integrated-delegated-provider-sql", ["node","tests/independent/workspace-provider-policy/migrations.mjs",getenv("CONFLUXOR_TEST_PGLITE_MODULE","")],
                {"legacy":r"legacy provider policy SQL and physical snapshot: (11) checks passed\.",
                 "portable":r"portable provider policy SQL and physical snapshot: (13) checks passed\."},tools=("node",))
    yield Suite("integrated-installed-incidents-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/installation-incidents","installed.py","test_installed_worker_evaluates_authorized_incident_aggregate"],
                {}, "local integration", ("dotnet","openssl"), "test bodies",postgres=True,expected_test_bodies=1)
    yield Suite("integrated-report-mutation-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/reporting/mutation-receipts","native_receipts.py"],
                {}, "local integration", ("dotnet",), "test bodies",postgres=True,expected_test_bodies=2)
    yield Suite("integrated-report-mutation-sql",["node","tests/independent/reporting/mutation-receipts/postgres-predicate.mjs",getenv("CONFLUXOR_TEST_PGLITE_MODULE","")],
                {name:name+r" PostgreSQL 17[.][0-9]+ committed-row predicate: (14) passed, 0 failed, 0 skipped[.]" for name in ("legacy","portable")},tools=("node",))
    yield Suite("integrated-workspace-delegation-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/workspace-provider-delegations","native_delegations.py"],
                {}, "local integration", ("dotnet",), "test bodies",postgres=True,expected_test_bodies=2)
    yield Suite("integrated-workspace-delegation-sql",["node","tests/independent/workspace-provider-delegations/postgres-wasm.mjs",getenv("CONFLUXOR_TEST_PGLITE_MODULE","")],
                {lineage:lineage+r" PostgreSQL 17[.][0-9]+: (13) SQL boundary checks passed[.]" for lineage in ("legacy","portable")},tools=("node",))
    yield Suite("integrated-stock-oidc-cutover",PYTHON+["tests/independent/recovery/management-oidc-cutover/run.py"],
                {"witnesses":r"Managed OIDC checks: (21) passed, 0 failed, 0 skipped[.]"},tools=("dotnet","openssl"),prerequisite=posix_final)
    yield Suite("integrated-work-source-coordinated",["dotnet","run","-c","Release","--project","tests/independent/governance/work-source-invocation/SourceInvocation.csproj","--","coordinated-epoch"],
                {"checks":r"Work source invocation checks: (13) passed, 0 failed, 0 skipped[.]"},tools=("dotnet",),prerequisite=posix_final)
    yield Suite("integrated-outcome-report-handoff",["dotnet","run","-c","Release","--project","tests/independent/governance/reporting-read-authority/ReportingReadAuthority.csproj","--","--handoff"],
                {"checks":r"Reporting HTTP handoff: (16) passed[.]"},tools=("dotnet",))
    yield Suite("integrated-team-workspace-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/team-workspace-creation","native_team.py"],
                {}, "local integration", ("dotnet",), "test bodies",postgres=True,expected_test_bodies=2)
    yield Suite("integrated-team-workspace-sql", ["node","tests/independent/team-workspace-creation/postgres-wasm.mjs",getenv("CONFLUXOR_TEST_PGLITE_MODULE","")],
                {lineage:lineage+r" PostgreSQL 17[.][0-9]+: (12) SQL boundary checks passed[.]" for lineage in ("legacy","portable")},tools=("node",))
    yield Suite("integrated-hot-window-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/personal-provider-retention","native_retention.py"],
                {}, "local integration", ("dotnet",), "test bodies",postgres=True,expected_test_bodies=2)
    yield Suite("integrated-installed-provider-config-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/provider-configuration","installed.py","test_installed_provider_configuration_loads_signed_model_and_rollback"],
                {}, "local integration", ("dotnet","openssl"), "test bodies",postgres=True,expected_test_bodies=1)
    yield Suite("integrated-installed-trust-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/installation-trust","installed.py","test_installed_trust_uses_negotiation_and_retained_status_counters"],
                {}, "local integration", ("dotnet","openssl"), "test bodies",postgres=True,expected_test_bodies=1)
    yield Suite("integrated-installed-queue-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/installation-queue","installed.py","test_installed_queue_observation_preserves_machine_authority"],
                {}, "local integration", ("dotnet","openssl"), "test bodies",postgres=True,expected_test_bodies=1)
    yield Suite("integrated-workspace-provider-policy-native",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/workspace-provider-policy","native_policy.py"],
                {}, "local integration", ("dotnet",), "test bodies",postgres=True,expected_test_bodies=2)
    yield Suite("integrated-workspace-name-sql", ["node","tests/independent/workspace-names/migrations.mjs",getenv("CONFLUXOR_TEST_PGLITE_MODULE","")],
                {lineage:lineage+r" workspace naming SQL and physical snapshot: (14) checks passed\." for lineage in ("legacy","portable")},tools=("node",))
    yield Suite("integrated-physical-login-cutover",PYTHON+["scripts/platform/v06-focused-suite.py","tests/independent/recovery/postgres-login-cutover","native_lifecycle.py"],
                {}, "local integration", ("dotnet","openssl"), "test bodies",postgres=True,expected_test_bodies=2,
                prerequisite="" if os.name=="posix" else "Requires POSIX peer control")
    yield Suite("integrated-personal-unresolved", ["dotnet","run","-c","Release","--project","tests/independent/personal-governance/Governance.csproj","--","--unresolved"],
                {"cases":r"Personal unresolved HTTP: (14) passed, 0 failed, 0 skipped\."},tools=("dotnet",))
    yield Suite("integrated-personal-unresolved-sql", ["node","tests/independent/personal-governance/cases.mjs",getenv("CONFLUXOR_TEST_PGLITE_MODULE","")],
                {name:"PASS "+re.escape(name)+(r" \[.+\]" if "indexed planning" in name else "") for name in ['root and child jointly require current governed case and exact independently attributed evidence', 'settlement removes a case and a newly witnessed child changes the final snapshot', 'bounded indexed planning against 10000 unrelated jobs and events', 'over-capacity run identifies exhausted budget for whole-response refusal']},tools=("node",))
    for name, project, label, count in (
            ("provider-registration", "provider-registration/Registration", "Provider registration checks", 20),
            ("provider-model-lifecycle", "provider-model-lifecycle/ProviderModelLifecycle", "Provider model lifecycle checks", 28),
            ("provider-qualification-read", "provider-qualification-read/ProviderQualificationRead", "Provider qualification disclosure", 9),
            ("engineering-execution", "engineering-execution/Execution", "Engineering execution checks", 12),
            ("engineering-routing", "engineering-routing/Routing", "Engineering routing checks", 13),
            ("telemetry-profiles", "telemetry-profiles/Profiles", "Telemetry profile checks", 16),
            ("installation-evaluation", "installation-evaluation/Evaluation", "Installation evaluation checks", 15),
            ("funding-allocations", "funding-allocations/Allocations", "Funding allocation checks", 12),
            ("workspace-delegated-policies", "workspace-delegated-policies/WorkspaceDelegatedPolicies", "Delegated workspace policies", 22),
            ("purpose-bound-observations", "purpose-bound-observations/Observations", "Purpose-bound observation checks", 10),
            ("recovery-receipts", "recovery-receipts/Recovery", "Recovery receipt checks", 7),
            ("personal-incidents", "personal-incidents/Incidents", "Personal incident checks", 8)):
        invocation = ["dotnet", "run", "-c", "Release", "--project", "tests/independent/"+project+".csproj"]
        tools = ("dotnet",)
        if name == "engineering-execution":
            invocation.extend(["--", shutil.which("git") or "git"])
            tools = ("dotnet", "git")
        yield Suite("integrated-"+name, invocation,
                    {"checks":rf"{label}: ({count}) passed, 0 failed, 0 skipped\."}, tools=tools,
                    prerequisite=posix_final if name == "provider-model-lifecycle" else "")
    pglite = getenv("CONFLUXOR_TEST_PGLITE_MODULE", "")
    yield Suite("integrated-provider-runtime-withdrawal", ["bash", "-c",
                'test -n "${CONFLUXOR_HYBRID_CURL_LIBRARY:-}" && test -n "${CONFLUXOR_HYBRID_CURL_SHA256:-}" && '
                'dotnet build --disable-build-servers -m:1 "$2/ProviderRuntime.csproj" && '
                'exec "$1" -I -B "$2/check.py" "$2/bin/Debug/net10.0/Confluxor.Workflows.Tests.dll" src/Confluxor.Worker/bin/Debug/net10.0/Confluxor.Worker.dll',
                "confluxor-provider-withdrawal", sys.executable, "tests/independent/recovery/provider-runtime-withdrawal"],
                {"checks":r"Stock provider withdrawal checks: (21) passed, 0 failed, 0 skipped\."},
                tools=("bash","dotnet","openssl"), prerequisite=posix_final)
    yield Suite("integrated-telemetry-profiles-sql", ["node","tests/independent/telemetry-profiles/migrations.mjs",pglite],
                {name+" "+check:re.escape(f"PASS {migration} {check}")
                 for name, migration in (("legacy", "32__telemetry_profiles"), ("portable", "portable.1032__telemetry_profiles"))
                 for check in ("exact schema boundary", "independently versioned append-only authority",
                               "exact rollback selection survives reopening")}, tools=("node",), unit="named assertions")
    yield Suite("integrated-installation-evaluation-sql", ["node","tests/independent/installation-evaluation/projection.mjs",pglite],
                {name:re.escape(f"PASS {database}: stock query isolates the enrolled workspace, rejects superseded policy and fences acknowledgement evidence")
                 for name, database in (("legacy", "engineering_orchestrator_test"), ("portable", "template1"))},
                tools=("node",), unit="named assertions")
    yield Suite("integrated-funding-allocations-sql", ["node","tests/independent/funding-allocations/migrations.mjs"],
                {name:re.escape(f"PASS {migration} portable shape, append-only role, duplicate operation, latest scheduler ceiling and untouched exposure")
                 for name, migration in (("legacy", "34__funding_allocations.sql"), ("portable", "portable.1034__funding_allocations.sql"))},
                tools=("node",), unit="named assertions")
    yield Suite("integrated-workspace-delegated-policies-sql", ["node","tests/independent/workspace-delegated-policies/migrations.mjs",pglite],
                {"legacy":r"33 delegated policy SQL checks: (12) passed\.",
                 "portable":r"portable\.1033 delegated policy SQL checks: (12) passed\."}, tools=("node",))
    for name, checks in (
            ("purpose-bound-observations", (
                "missing durable consumer is withheld",
                "exact scope distinguishes durable losses from foreign events and acknowledged rows",
                "actual retained evidence sets pending without changing the loss total")),
            ("recovery-receipts", (
                "unrecorded receipt has no terminal projection",
                "exact terminal settlement and database event time are returned",
                "foreign workspace, job, dispatch and stale ledger version disclose nothing",
                "uncertain evidence cannot become a confirmed recovery receipt")),
            ("personal-incidents", (
                "only an exact attributed failed verification with current registration and terminal settlement is projected",
                "another recipient cannot see the attributed receipt",
                "old evidence beyond the run scan reports suppressed coverage"))):
        yield Suite("integrated-"+name+"-sql", ["node","tests/independent/"+name+"/projection.mjs",pglite],
                    {check:re.escape("PASS "+check) for check in checks}, tools=("node",), unit="named assertions")
    yield Suite("core-dependencies",PYTHON+["governance/architecture.py","src/Confluxor.Core/Confluxor.Core.csproj"],
                {"architecture":r"Core architecture dependency check passed\."},unit="static gate")
    baseline = "e3a7d89a3a8db36554942c417be9328f71cd7212"
    migrations = "src/Orchestrix.Persistence.PostgreSql/Migrations/Sql"
    names = subprocess.check_output(["git","ls-tree","-r","--name-only",baseline,"--",migrations],
                                    cwd=ROOT,text=True).splitlines()
    if len(names) != 20 or not all(name.endswith(".sql") for name in names):
        raise ValueError("V01 baseline migration inventory unavailable")
    yield Suite("immutable-migrations",["git","diff","--exit-code",baseline,"--",*names],{},
                tools=("git",),unit="static gate")
    yield Suite("development-integrity",PYTHON+["governance/development.py","check","--base",baseline,
                                                "--worktree"],{},tools=("git",),unit="static gate")
    for name,reason in {
        "strict-codex-live":"Requires preventive capability and separate live-product authority",
        "hosted-draft":"Requires separate hosted-publication authority",
        "production-database":"Requires separate production authority",
        "target-platform-matrix":"Requires each target environment",
        "docker-containment":"Requires explicit isolated daemon, image, config and socket",
        "operational-benchmark":"Independent target deployment capacity acceptance after local paired runtime benchmark",
    }.items():
        yield Suite(name,[],{}, "platform-specific" if name in ("target-platform-matrix","docker-containment","operational-benchmark") else "live",prerequisite=reason)


V1_WITHDRAWALS = {
    "v04-qualified-runtime-probe": "Controlled paired profile measurements",
    "v04-paired-runtime": "Controlled paired reference Mac performance qualification (R-OBS-026)",
    "v04-1-scheduling-growth": "Controlled historical growth performance qualification",
    "target-platform-matrix": "Dedicated additional target platform qualification",
    "docker-containment": "Dedicated container deployment qualification",
    "operational-benchmark": "Dedicated target deployment capacity qualification",
}


def reference_inventory():
    path = Path(ENGINEERING_CUSTODY)
    yield Suite("v1-engineering-custody", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name], {}, tools=("git",), unit="test bodies",
                expected_test_bodies=10)
    path = Path(SESSION_BACKUP_REF)
    yield Suite("v1-session-backup-ref", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name], {}, tools=("git",), unit="test bodies",
                expected_test_bodies=3)
    for suite in inventory():
        if suite.name not in V1_WITHDRAWALS:
            yield suite
            continue
        yield replace(suite, withdrawal=V1_WITHDRAWALS[suite.name])
        if suite.name == "v04-qualified-runtime-probe":
            yield Suite("v1-telemetry-loopback-tls", PYTHON + ["benchmarks/observability_profile_probe.py", "--functional-only"],
                        {"tls": r"Telemetry loopback TLS accepts the trusted peer and rejects the untrusted peer\."},
                        "local integration", ("dotnet", "openssl"), unit="functional scenario")
        if suite.name == "v04-1-scheduling-growth":
            yield Suite("v1-postgresql-scheduling-structure", PYTHON + ["benchmarks/scheduling_growth.py", "--functional-only"],
                        {"structure": r"PostgreSQL scheduling structure, scoped members and mutation projection passed\."},
                        "local integration", ("dotnet", "git"), postgres=True, unit="functional scenario")

    path = Path(V08_JOURNEYS)
    yield Suite("v08-local-source-delivery", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name, "LocalSourceDelivery"], {}, "local integration",
                ("dotnet", "git", "openssl", "docker"), "test bodies",
                postgres=True, expected_test_bodies=2)
    yield Suite("v08-remote-source-delivery", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name, "RemoteSourceDelivery"], {}, "local integration",
                ("dotnet", "git", "openssl", "docker"), "test bodies",
                postgres=True, expected_test_bodies=2)

    yield Suite("v08-admission", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name, "Admission"], {}, "local integration",
                ("dotnet", "git", "openssl", "docker", "node", "npm"), "test bodies",
                postgres=True, expected_test_bodies=3)
    yield Suite("v08-execution-boundary", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name, "ExecutionBoundary"], {}, "local integration",
                ("dotnet", "git", "openssl", "docker"), "test bodies",
                postgres=True, expected_test_bodies=2)
    yield Suite("v08-recovery", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name, "Recovery"], {}, "local integration",
                ("dotnet", "git", "openssl", "docker"), "test bodies",
                postgres=True, expected_test_bodies=2)
    yield Suite("v08-at09-native", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), path.name, "GuardedDelivery"], {}, "local integration",
                ("dotnet",), "test bodies", expected_test_bodies=1)
    yield Suite("v08-registration-contract", PYTHON + ["scripts/platform/v06-focused-suite.py",
                path.parent.as_posix(), Path(V08_REGISTRATION).name, "RegistrationContract"], {},
                tools=("git",), unit="test bodies", expected_test_bodies=1)



def v09_installed_inventory():
    """Mandatory V09 gates, kept separate from the preserved V08 inventory."""
    return (
        ("v09-personal-account-boundary", 35, "apple-silicon"),
        ("v09-native-listener-import", 20, "reference-mac"),
        ("v09-native-rehearsal-postgresql", 12, "reference-mac"),
        ("v09-named-profile-boundary", 10, "apple-silicon"),
        ("v09-personal-portal-session", 2, "node"),
        ("v09-personal-execution-provisioning", 16, "reference-mac"),
        ("v09-managed-execution-capacity", 12, "reference-mac"),
        ("v09-managed-work-source-transport", 3, "reference-mac"),
        ("v09-workspace-run-projection", 8, "dotnet"),
        ("v09-member-build-activity", 16, "dotnet"),
        ("v09.1-personal-metered-capacity", 7, "reference-mac"),
    )


def verify_v09(args, parser):
    inventory = v09_installed_inventory()
    if set(args.only) - {entry[0] for entry in inventory}:
        parser.error("unknown V09 verification suite")
    if args.v09_receipts and args.list:
        parser.error("--v09-receipts applies only to execution")
    if args.list:
        for name, count, platform_name in inventory:
            if not args.only or name in args.only:
                print(f"{name} {count} {platform_name}")
        return 0
    command = PYTHON + ["scripts/platform/v09-focused-suite.py"]
    if args.v09_receipts:
        command += ["--receipts", str(args.v09_receipts.resolve())]
    selected = [name for name, _, _ in inventory if not args.only or name in args.only]
    statuses = [subprocess.run(command + [name], cwd=ROOT).returncode for name in selected]
    return int(any(statuses))


def retained_v07_inventory():
    for fixture, count, tools, database in (
        (V07_INSTALLERS, 7, V07_PACKAGE_TOOLS, False),
        (V07_GUARDRAIL_HISTORY, 2, ("dotnet",), True),
    ):
        path = Path(fixture)
        yield Suite(fixture.removesuffix(".py").replace("/", "-"),
                    PYTHON + ["scripts/platform/v06-focused-suite.py", path.parent.as_posix(), path.name],
                    {}, "local integration" if database else "offline", tools, "test bodies",
                    postgres=database, expected_test_bodies=count)


def corroborate(suite, output):
    counts={}
    if suite.expected_test_bodies is not None:
        from verification_receipts import FOCUSED_RECEIPT
        receipts = [match.groupdict() for line in output.splitlines()
                    if (match := FOCUSED_RECEIPT.fullmatch(line))]
        if len(receipts) != 1:
            raise ValueError(f"expected exactly one focused execution receipt, found {len(receipts)}")
        receipt = receipts[0]
        expected = suite.expected_test_bodies
        if (expected <= 0 or receipt["passed"] != "true"
                or any(int(receipt[field]) != expected for field in ("selected", "testsRun", "testBodies"))
                or any(int(receipt[field]) for field in ("errors", "failures", "skipped"))):
            raise ValueError(f"focused execution receipt does not corroborate {expected} test bodies")
        counts.update(selected=expected, testsRun=expected, testBodies=expected)
    for label, pattern in suite.summaries.items():
        matches = list(re.finditer(r"^[ \t]*(?:"+pattern+r")[ \t]*$",output,re.M))
        if len(matches)!=1:
            raise ValueError(f"expected exactly one successful {label} summary, found {len(matches)}")
        if label != "result" and not label.startswith("expected_platform_skip"):
            counts[label]=int(matches[0][1]) if matches[0].lastindex else 1
    allowed = ()
    if suite.name == "portable-MilestoneP2" and sys.platform == "linux":
        allowed = (LINUX_P2_ACL_SKIP, "Milestone P.2 independent .NET tests: 14 passed, 0 failed, 1 skipped.")
    elif suite.name == "portable-MilestoneP2" and sys.platform == "win32":
        allowed = (*WINDOWS_P2_SKIPS, "Milestone P.2 independent .NET tests: 10 passed, 0 failed, 5 skipped.")
    elif suite.name == "portable-MilestoneG" and sys.platform == "win32":
        allowed = (WINDOWS_G_QUEUE_SKIP,)
    if allowed:
        output = "\n".join(line for line in output.splitlines() if line.strip() not in allowed)
    if re.search(r"^(?:[\w-]+ )?SKIP\b|\b[1-9][0-9]* skipped\b", output,re.M):
        raise ValueError("unexpected skip")
    return counts


def input_digest():
    """Identify the working tree actually tested, including unstaged source and new fixtures."""
    names = subprocess.check_output(
        ["git", "ls-files", "-cz", "--others", "--exclude-standard"], cwd=ROOT).split(b"\0")
    digest = hashlib.sha256()
    for name in sorted(set(names) - {b""}):
        path = ROOT / os.fsdecode(name)
        digest.update(name + b"\0")
        if path.is_symlink():
            digest.update(b"symlink:" + os.fsencode(os.readlink(path)))
        elif path.is_file():
            digest.update(path.stat().st_mode.to_bytes(4,"big"))
            digest.update(hashlib.sha256(path.read_bytes()).digest())
        else:
            digest.update(b"missing")
    return digest.hexdigest()


def native_hybrid_bridge():
    from verification_receipts import ReceiptError, approved_hybrid_environment
    try:
        return approved_hybrid_environment(os.environ)
    except (OSError, ReceiptError):
        return None


def native_hybrid_scratch():
    from verification_receipts import ReceiptError, physical_hybrid_scratch
    try:
        return physical_hybrid_scratch(os.environ)
    except (OSError, ReceiptError):
        return None


def missing_prerequisites(suite):
    if suite.name == "native-apple-foundation-models" and not (
            sys.platform == "darwin" and platform.machine() == "arm64"
            and int(platform.mac_ver()[0].split(".")[0]) >= 27):
        return "Requires macOS 27+ arm64"
    extra_pg = [tool for tool in suite.tools if tool in ("pg_dump", "pg_restore")]
    if extra_pg:
        try:
            postgres_fixture.check_tools(extra_pg)
        except postgres_fixture.PrerequisiteError as error:
            return str(error)
    missing = [tool for tool in suite.tools if tool not in extra_pg and shutil.which(tool) is None]
    if missing:
        return "missing executables: " + ", ".join(missing)
    if uses_browser(suite):
        try:
            browser_tools.inspect(browser_tools.environment())
        except (ValueError, OSError, subprocess.SubprocessError) as error:
            return f"{error}. Run python3 -I -B scripts/browser_tools.py --install"
    if suite.name == "v08-admission":
        try:
            browser_tools.inspect_portal_build()
        except (KeyError, ValueError, OSError) as error:
            return f"{error} Restore the exact portal lock with npm ci --ignore-scripts in frontend/portal."
    return v1_reference_extensions.missing_prerequisite(suite.name)


def observed_command(suite, path, env, progress):
    from benchmark_progress import parse_progress
    from verification_receipts import safe_lines
    patterns = [re.compile(r"^[ \t]*(?:" + p + r")[ \t]*$") for p in suite.summaries.values()]
    latest = time.time()
    with path.open("x") as log, subprocess.Popen(suite.command, cwd=ROOT, stdout=subprocess.PIPE,
                                                  stderr=subprocess.STDOUT, env=env) as child:
        failures = []
        def read_output():
            nonlocal latest
            try:
                for raw in child.stdout:
                    line = raw.decode(errors="replace").rstrip("\r\n")
                    latest = time.time()
                    event = parse_progress(line)
                    if event:
                        progress("executing", latest, benchmark=event)
                    for safe in safe_lines(suite, patterns, line):
                        log.write(safe + "\n")
            except Exception as error:
                failures.append(type(error).__name__)
            finally:
                child.stdout.close()
        reader = threading.Thread(target=read_output, daemon=True)
        reader.start()
        try:
            while reader.is_alive():
                reader.join(10)
                if reader.is_alive():
                    quiet = time.time() - latest
                    state = "stalled" if quiet >= 300 else ("waiting" if quiet >= 10 else "executing")
                    progress(state, latest, heartbeat=True)
            result = child.wait()
        except BaseException:
            child.terminate()
            raise
        if failures:
            raise ValueError("Suite output observation failed")
        return result


LOCAL_EXTERNAL_PLACEHOLDERS = {"strict-codex-live", "hosted-draft", "production-database"}


def enforce_cumulative_dispositions(suites):
    """A prerequisite label cannot remove an executable mandatory selector."""
    for suite in suites:
        if suite.withdrawal != V1_WITHDRAWALS.get(suite.name, ""):
            raise ValueError(f"Unexpected cumulative withdrawal: {suite.name}")
        if suite.prerequisite and not suite.withdrawal and (
                suite.name not in LOCAL_EXTERNAL_PLACEHOLDERS or suite.kind != "live"
                or suite.command or suite.summaries):
            raise ValueError(f"Unauthorized cumulative prerequisite exclusion: {suite.name}")
        if suite.name in LOCAL_EXTERNAL_PLACEHOLDERS and not suite.prerequisite:
            raise ValueError(f"Lost external authorization prerequisite: {suite.name}")


def cumulative_inventory(receipts=None):
    import v1_additive

    suites = [*reference_inventory(), *retained_v07_inventory(), *v1_reference_extensions.inventory(Suite, PYTHON)]
    # The historical selector records platform exclusion. Cumulative verification
    # must instead report unavailable Apple hardware as a blocking prerequisite.
    suites = [replace(s, prerequisite="") if (
        s.name == "native-apple-foundation-models" and s.kind == "platform-specific"
        and s.prerequisite == "Requires macOS 27+ arm64"
        and s.command == PYTHON + ["scripts/verify_apple_model.py"]) else s for s in suites]
    for name, count, applicability in v09_installed_inventory():
        command = PYTHON + ["scripts/platform/v09-focused-suite.py", name]
        if receipts:
            command += ["--receipts", str(receipts.resolve())]
        suites.append(Suite(name, command, {"checks": re.escape(name) + rf": passed \(({count})/{count}\); .+"},
                            f"installed {applicability}"))
    for name, row in v1_additive.registry().items():
        count = row["count"]
        suites.append(Suite(name, PYTHON + ["scripts/v1_additive.py", name],
                            {"checks": rf"V1 additive {re.escape(name)}: ({count}) passed, 0 failed, 0 skipped\."},
                            "mandatory additive"))
    if len(suites) != len({suite.name for suite in suites}):
        raise ValueError("Duplicate cumulative verification selector")
    enforce_cumulative_dispositions(suites)
    required_dispositions = LOCAL_EXTERNAL_PLACEHOLDERS | V1_WITHDRAWALS.keys()
    if not required_dispositions <= {suite.name for suite in suites}:
        raise ValueError("Incomplete cumulative disposition inventory")
    return suites


def main():
    from verification_receipts import NATIVE_HYBRID_SELECTOR

    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--only",action="append",default=[],help="exact suite name; repeatable")
    parser.add_argument("--list",action="store_true")
    parser.add_argument("--release-counts", action="store_true",
                        help="emit registered case counts for the complete release inventory")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--resume-native", action="store_true", help="execute or resume the exact registered native inventory")
    modes.add_argument("--cumulative", action="store_true", help="verify all applicable V1 reference and approved additive suites")
    modes.add_argument("--v09-required", action="store_true", help="select the mandatory V09 gate inventory")
    modes.add_argument("--evaluate-native", action="store_true", help="validate witnessed suites and regenerate the evaluation")
    parser.add_argument("--historical-native", action="store_true",
                        help="use the historical native inventory for an older milestone")
    parser.add_argument("--v09-receipts", type=Path, help="private evidence directory for accepted V09 native receipts")
    args=parser.parse_args()
    if args.release_counts and not (args.cumulative and args.list and not args.only):
        parser.error("--release-counts requires an unfiltered --cumulative --list")
    if args.v09_receipts and not (args.v09_required or args.cumulative):
        parser.error("--v09-receipts requires --v09-required or --cumulative")
    if args.v09_required:
        if args.historical_native:
            parser.error("--historical-native is separate from the V09 inventory")
        return verify_v09(args, parser)
    if args.historical_native and not (args.resume_native or args.evaluate_native):
        parser.error("--historical-native requires a native mode")
    if not args.list:
        from engineering_custody import CustodyError, verification_checkout, verify
        try:
            verification_checkout(ROOT)
            evidence = ROOT / "diagnostics" / ("registered" if args.resume_native or args.evaluate_native else "v02")
            verify(os.environ["CONFLUXOR_ENGINEERING_CUSTODY"], [evidence])
        except (OSError, CustodyError, subprocess.SubprocessError) as error:
            parser.exit(1, f"Engineering custody rejected: {error}\n")
    if args.resume_native or args.evaluate_native:
        if args.only or args.list:
            parser.error("native acceptance requires the entire registered inventory")
        import verification_receipts
        return verification_receipts.native_main(ROOT, list(inventory() if args.historical_native else reference_inventory()),
                                                 input_digest, corroborate, args.resume_native)
    suites=cumulative_inventory(args.v09_receipts) if args.cumulative else list(reference_inventory())
    if not args.cumulative and (args.list or args.only):
        suites.extend(suite for suite in retained_v07_inventory()
                      if args.list or suite.name in args.only)
    if set(args.only)-{s.name for s in suites}: parser.error("unknown suite")
    mandatory_inventory = sum(not s.prerequisite and not s.withdrawal for s in suites)
    if args.only: suites=[s for s in suites if s.name in args.only]
    if args.release_counts:
        import v1_additive
        counts = {s.name: s.expected_test_bodies for s in suites}
        counts.update({name: row["count"] for name, row in v1_additive.registry().items()})
        counts.update({name: count for name, count, _ in v09_installed_inventory()})
        print(json.dumps(counts, sort_keys=True))
        return 0
    if args.list:
        for s in suites:
            print(s.name, s.kind, "withdrawn: " + s.withdrawal if s.withdrawal else s.prerequisite)
        return 0
    os.umask(0o077)
    # Keep NuGet's vulnerability-data cache writable in a workspace-only environment.
    os.environ.setdefault("NUGET_HTTP_CACHE_PATH", str(ROOT / "diagnostics/nuget-http"))
    if sys.platform == "darwin":
        # ASP.NET config file reload remains enabled without a macOS event service.
        os.environ.setdefault("DOTNET_USE_POLLING_FILE_WATCHER", "1")
    destination=ROOT/"diagnostics/v02"
    destination.mkdir(parents=True,exist_ok=True)
    out=Path(tempfile.mkdtemp(dir=destination,prefix="verification-"))
    print(out.relative_to(ROOT),flush=True)
    from verification_receipts import atomic
    head, tree = subprocess.check_output(["git", "rev-parse", "HEAD", "HEAD^{tree}"], cwd=ROOT, text=True).splitlines()
    dirty=bool(subprocess.check_output(["git","status","--porcelain"],cwd=ROOT))
    initial_digest=input_digest()
    report={"revision":head,"tree":tree,"input_sha256":initial_digest,"uncommitted_inputs":dirty,"platform":platform.platform(),"suites":[]}
    postgres_blocker = ""
    if any(s.postgres and not s.prerequisite and not s.withdrawal for s in suites):
        preflight = postgres_fixture.run_preflight()
        receipt = out / "postgresql-preflight.json"
        receipt.write_text(json.dumps(preflight, indent=2) + "\n")
        report["postgresql_preflight"] = {"status": preflight["status"], "log": receipt.name}
        if preflight["status"] != "passed":
            postgres_blocker = f"PostgreSQL prerequisite [{preflight['status']}]. See {receipt.name}"
        print("PostgreSQL preflight", preflight["status"], receipt.name, flush=True)
    from verification_receipts import progress
    started = time.monotonic()
    total = sum(not s.prerequisite and not s.withdrawal for s in suites)
    passed = failed = 0
    for s in suites:
        def announce(state, latest, **extra):
            progress(state, {"total": total, "mandatoryInventory": mandatory_inventory, "passed": passed,
                             "failed": failed, "reused": 0, "outstanding": total - passed - failed},
                     started, latest, suite=s.name, index=min(total, passed + failed + 1), **extra)
        result={"id":s.name,"class":s.kind,"command":s.command,"unit":s.unit,"exit":None}
        if s.withdrawal: result.update(status="withdrawn",reason=s.withdrawal)
        elif s.prerequisite: result.update(status="excluded",reason=s.prerequisite)
        elif s.postgres and postgres_blocker:
            result.update(status="unavailable", reason=postgres_blocker)
        elif missing := missing_prerequisites(s): result.update(status="unavailable",reason=missing)
        elif s.name == NATIVE_HYBRID_SELECTOR and (bridge := native_hybrid_bridge()) is None:
            result.update(status="unavailable", reason="Missing, conflicting, or unverified approved native hybrid bridge")
        elif s.name == NATIVE_HYBRID_SELECTOR and (scratch := native_hybrid_scratch()) is None:
            result.update(status="unavailable", reason="Native hybrid scratch directory cannot be resolved")
        else:
            path=out/(s.name+".log")
            announce("executing", time.time())
            env = browser_tools.environment() if uses_browser(s) else None
            if s.name == NATIVE_HYBRID_SELECTOR:
                env = {**os.environ, **bridge, **scratch}
            with ExitStack() as stack:
                if sys.platform == "darwin" and s.name in MACOS_PRIVATE_GIT_SCRATCH:
                    # These fixtures use Git's implicit scratch root. Give each suite its own
                    # physical temp directory so shared owner-lock state cannot affect the run.
                    scratch = stack.enter_context(tempfile.TemporaryDirectory(
                        prefix="confluxor-verify-", dir="/private/tmp"))
                    env = {**(os.environ if env is None else env), "TMPDIR": scratch}
                result["exit"] = observed_command(s, path, env, announce)
            with path.open("rb") as evidence:
                os.fsync(evidence.fileno())
                result["log_sha256"] = hashlib.file_digest(evidence, "sha256").hexdigest()
            output=path.read_text(errors="replace")
            try:
                if s.kind == "mandatory additive" and result["exit"] == 77:
                    from verification_receipts import ADDITIVE_PREREQUISITE
                    markers = [line for line in output.splitlines() if ADDITIVE_PREREQUISITE.fullmatch(line)]
                    reason = (markers[0].split("=", 1)[1] if len(markers) == 1
                              else "missing or ambiguous fixture prerequisite diagnostic")
                    result.update(status="unavailable", reason=f"{reason}; see {path.name}")
                elif result["exit"]: raise ValueError(f"process exit {result['exit']}")
                else: result.update(counts=corroborate(s,output),status="passed")
            except ValueError as exc:
                result.update(status="failed",reason=str(exc))
                # A tagged exception originates at the fixture boundary. An assertion or budget
                # failure stays local to its suite and never disables subsequent database checks.
                marker = re.search(r"^prerequisite=([a-z-]+)$", output, re.M)
                if s.postgres and marker:
                    postgres_blocker = f"PostgreSQL prerequisite [{marker[1]}]. See {path.name}"
                    result["reason"] = postgres_blocker
        passed += result["status"] == "passed"
        failed += result["status"] in ("unavailable", "failed")
        report["suites"].append(result)
        atomic(out/"summary.json", report, replace=True)
        print(s.name,result["status"],result.get("counts",result.get("reason")),flush=True)
    report["stable_inputs"] = initial_digest == input_digest()
    report["complete"] = (len(report["suites"]) == len(suites) and report["stable_inputs"] and
                          all(r["status"] in ("passed","excluded","withdrawn") for r in report["suites"]))
    atomic(out/"summary.json", report, replace=True)
    if not report["stable_inputs"]:
        print("Working tree changed during verification; see revision and input digest.",flush=True)
    print(json.dumps({"complete": report["complete"], "receipt": str((out/"summary.json").relative_to(ROOT)),
                      "passed": passed, "failedOrUnavailable": failed, "selectedMandatory": total}), flush=True)
    return int(not report["complete"])


if __name__=="__main__":
    sys.exit(main())
