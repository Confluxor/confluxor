#!/usr/bin/env python3
"""Local V1 regression inventory. Detailed child-process output stays under diagnostics."""
import argparse
from dataclasses import dataclass, replace
import hashlib
import json
import os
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
import postgres_fixture

PYTHON = [sys.executable, "-I", "-B"]
CASES = r"([1-9][0-9]*) passed, 0 failed, 0 skipped\."
LINUX_P2_ACL_SKIP = "P2 SKIP MountedBackendRejectsMacAclGrants (platform-specific case)"
PROJECTS = ("Context ManagedTools Management MemberCredits Observability Persistence "
            "Providers.Codex Routing RuntimeTelemetry WorkSources Workflows").split()
PORTABLE = ("CoreApiIdentity CoreClarification CoreScheduledExecution CoreStepInput MilestoneB "
            "MilestoneBDatabase MilestoneBDispatch MilestoneC MilestoneG MilestoneP2 T01Identity "
            "T01Membership T05BuildReview T05DraftPublisher T05ExactApproval").split()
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
tests/independent/governance/test_browser_tools.py
tests/independent/governance/test_development_profile.py
tests/independent/governance/test_integrity.py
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
tests/independent/pilot/test_t07_postgresql.py
tests/independent/pilot/test_v06_archive.py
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
    "tests/independent/containers/launcher_receipt_isolation.py": (1, (), False),
    "tests/independent/engineering/v06_joined_pilot_refusals_postgresql.py": (1, ("dotnet", "git", "openssl", "node"), True),
    "tests/independent/engineering/v06_prepaid_https_postgresql.py": (1, ("dotnet", "git", "openssl"), True),
    "tests/independent/engineering/v06_prepaid_https_observer.py": (2, ("dotnet", "git", "openssl"), True),
    "tests/independent/persistence/v06_guardrail_revocation_postgresql.py": (1, ("dotnet",), True),
    "tests/independent/persistence/v06_guardrail_authority_postgresql.py": (2, ("dotnet",), True),
    "tests/independent/pilot/archive_key_links.py": (1, ("openssl",), False),
}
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
    return suite.name.startswith("browser-") or suite.name in {"tests-independent-engineering-test_v06_clients_postgresql",
        "tests-independent-engineering-test_v06_pilot_postgresql",
        "tests-independent-engineering-v06_joined_pilot_refusals_postgresql"}


def check_registration(glob, expected):
    actual = {p.relative_to(ROOT).as_posix() for p in ROOT.glob(glob)}
    if actual != set(expected):
        raise ValueError(f"{glob}: registration differs: {sorted(actual ^ set(expected))}")


def inventory():
    projects = {name: f"tests/Orchestrix.{name}.Tests/Orchestrix.{name}.Tests.csproj" for name in PROJECTS}
    check_registration("tests/Orchestrix.*.Tests/*.csproj", projects.values())
    check_registration("tools/OrchestrixHost/tests/*Checks.cs",
                       [f"tools/OrchestrixHost/tests/{n}Checks.cs" for n in PORTABLE])
    for root in ("governance/tests", "tests/independent"):
        check_registration(root + "/**/test_*.py", [p for p in PY_SOURCES if p.startswith(root)])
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
                'test -n "${ORCHESTRIX_HYBRID_CURL_LIBRARY:-}" && '
                'dotnet build -m:1 --nologo "$2/SourceInvocation.csproj" && '
                'exec "$1" -I -B "$2/test_hybrid_loopback.py" "$2/bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll" "$ORCHESTRIX_HYBRID_CURL_LIBRARY"',
                "orchestrix-strict-source", sys.executable, str(Path(file).parent)],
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
        if os.name != "posix" and path.stem in ("launcher_receipt_isolation", "archive_key_links"):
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
    yield Suite("core-dependencies",PYTHON+["governance/architecture.py","src/Orchestrix.Core/Orchestrix.Core.csproj"],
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
        if label not in ("result", "expected_platform_skip"):
            counts[label]=int(matches[0][1]) if matches[0].lastindex else 1
    if suite.name == "portable-MilestoneP2" and sys.platform == "linux":
        allowed = (LINUX_P2_ACL_SKIP, "Milestone P.2 independent .NET tests: 14 passed, 0 failed, 1 skipped.")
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


def missing_prerequisites(suite):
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
    return ""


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


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--only",action="append",default=[],help="exact suite name; repeatable")
    parser.add_argument("--list",action="store_true")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--resume-native", action="store_true", help="execute or resume the exact registered native inventory")
    modes.add_argument("--evaluate-native", action="store_true", help="validate witnessed suites and regenerate the evaluation")
    parser.add_argument("--historical-native", action="store_true",
                        help="use the historical native inventory for an older milestone")
    args=parser.parse_args()
    if args.historical_native and not (args.resume_native or args.evaluate_native):
        parser.error("--historical-native requires a native mode")
    if args.resume_native or args.evaluate_native:
        if args.only or args.list:
            parser.error("native acceptance requires the entire registered inventory")
        import verification_receipts
        return verification_receipts.native_main(ROOT, list(inventory() if args.historical_native else reference_inventory()),
                                                 input_digest, corroborate, args.resume_native)
    suites=list(reference_inventory())
    if set(args.only)-{s.name for s in suites}: parser.error("unknown suite")
    mandatory_inventory = sum(not s.prerequisite and not s.withdrawal for s in suites)
    if args.only: suites=[s for s in suites if s.name in args.only]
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
    head=subprocess.check_output(["git","rev-parse","HEAD"],cwd=ROOT,text=True).strip()
    dirty=bool(subprocess.check_output(["git","status","--porcelain"],cwd=ROOT))
    initial_digest=input_digest()
    report={"revision":head,"input_sha256":initial_digest,"uncommitted_inputs":dirty,"platform":platform.platform(),"suites":[]}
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
        else:
            path=out/(s.name+".log")
            announce("executing", time.time())
            env = browser_tools.environment() if uses_browser(s) else None
            result["exit"] = observed_command(s, path, env, announce)
            output=path.read_text(errors="replace")
            try:
                if result["exit"]: raise ValueError(f"process exit {result['exit']}")
                result.update(counts=corroborate(s,output),status="passed")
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
        (out/"summary.json").write_text(json.dumps(report,indent=2)+"\n")
        print(s.name,result["status"],result.get("counts",result.get("reason")),flush=True)
    report["stable_inputs"] = initial_digest == input_digest()
    report["complete"] = (len(report["suites"]) == len(suites) and report["stable_inputs"] and
                          all(r["status"] in ("passed","excluded","withdrawn") for r in report["suites"]))
    (out/"summary.json").write_text(json.dumps(report,indent=2)+"\n")
    if not report["stable_inputs"]:
        print("Working tree changed during verification; see revision and input digest.",flush=True)
    print(json.dumps({"complete": report["complete"], "receipt": str((out/"summary.json").relative_to(ROOT)),
                      "passed": passed, "failedOrUnavailable": failed, "selectedMandatory": total}), flush=True)
    return int(not report["complete"])


if __name__=="__main__":
    sys.exit(main())
