"""Exercise the production scheduler's qualified imported stage contract on synthetic records."""

import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from xml.sax.saxutils import escape


PROGRAM = r"""
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = DateTimeOffset.UnixEpoch.AddYears(50);
var workspace = Guid.NewGuid();
var requester = Guid.NewGuid();
var run = Guid.NewGuid();
var task = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var child = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var revision = new string('a', 64);
var sourcePin = new string('b', 64);
var executionPin = new string('c', 64);
var prompt = new string('D', 64);
var source = new EngineeringSourceBaseline(workspace, run, repository, sourcePin, new string('e', 64));
var route = new RouteIdentity("qualified-local", "fixture-model");
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), revision), repository, "remote-git", sourcePin,
    executionPin, new(workspace, Guid.NewGuid(), "123"));
var intent = new EngineeringRunIntent(workspace, requester, Guid.NewGuid(), project, Guid.NewGuid(), 1, task,
    revision, true, run, WorkflowMode.Build, policy, new string('f', 64));
var binding = new EngineeringIntentExecution(intent, source, route, revision, sourcePin, 0);
var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false).Select(role =>
    new EngineeringStageGrant(role, route.ProviderId, route.Model, ExecutionFunding.Local, 0, 1024))])
{
    QualifiedIntentGrant = binding.GrantRevision,
    QualifiedGrantExpiresAt = now.AddMinutes(1)
};
var parentInputs = new ScheduledStepInputs(new(1, executionPin, "build", WorkflowMode.Build, [], []),
    intent.DirectAuthority(), run.ToString("N"), []) { EngineeringIntent = binding, StageGraph = graph };
var parent = new ScheduledJob(new(run, route.ProviderId, task.ToString("D"), project.ToString("D"), "build", revision,
    ExecutionFunding.Local, [], now), ScheduledState.Queued, now, now, 0, 1, Governed: true);
var checkpoint = new ClarificationEvent(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, now,
    requester, parentInputs, []);
var stageRevision = EngineeringStageGraph.QualifiedStageRevision(binding.GrantRevision, child, "author");
var stageInputs = parentInputs with
{
    Definition = new(1, stageRevision, "author", WorkflowMode.Analyze, [], []),
    EngineeringPolicyDigest = executionPin,
    EngineeringIntent = null,
    StageGraph = null,
    ContextReceipt = new(1, source.Digest, executionPin, route.Model, route.ProviderId, "author",
        new(4096, 4096, 1024, 256), [], prompt)
};
var work = parent.Work with { Id = child, WorkReference = $"v02-stage:{run:N}:{checkpoint.Id:N}:author:{prompt}" };
var lease = new LeaseIdentity(child, "worker", Guid.NewGuid(), 1);
var settled = new ScheduledJob(work, ScheduledState.Completed, now, null, 1, 3, lease, now.AddMinutes(1),
    dispatch, TerminalConfirmed: true, Governed: true);
var observation = new ClarificationEvent(Guid.NewGuid(), child, 2, ClarificationEventKind.Dispatched, now,
    requester, stageInputs, [])
{
    ProviderDispatch = new(workspace, requester, child, dispatch, lease.Epoch, route.ProviderId, route.Model,
        ExecutionFunding.Local, binding.RouteVersion, null, revision, sourcePin)
};
var evidence = new EngineeringRunEvidence(settled, observation, true, false, $"execution:{dispatch:N}");

switch (args.Single())
{
    case "bound-settlement":
        Check(evidence.ConfirmsGeneratedStage(parent, checkpoint, "author", dispatch), "exact settled stage");
        var wrongPrompt = stageInputs with { ContextReceipt = stageInputs.ContextReceipt! with { PromptSha256 = revision } };
        Check(!(evidence with { Current = observation with { Inputs = wrongPrompt } })
            .ConfirmsGeneratedStage(parent, checkpoint, "author", dispatch), "different request digest");
        var wrongBudget = stageInputs with
        {
            ContextReceipt = stageInputs.ContextReceipt! with { Budget = new(4096, 4096, 2048, 256) }
        };
        Check(!(evidence with { Current = observation with { Inputs = wrongBudget } })
            .ConfirmsGeneratedStage(parent, checkpoint, "author", dispatch), "different output ceiling");
        var wrongActor = observation.ProviderDispatch! with { Principal = Guid.NewGuid() };
        Check(!(evidence with { Current = observation with { ProviderDispatch = wrongActor } })
            .ConfirmsGeneratedStage(parent, checkpoint, "author", dispatch), "different dispatch actor");
        Check(!(evidence with { HasExactReceipt = false }).ConfirmsGeneratedStage(parent, checkpoint, "author", dispatch),
            "unsettled effect");
        break;
    case "whole-graph":
        Check(graph.Within(0) && graph.Grants.Select(g => g.Role).SequenceEqual(
            new[] { "author", "review", "author-revision", "review-revision" }), "four zero-dollar stages");
        Check(!(graph with { Grants = graph.Grants.RemoveAt(3) }).Within(0), "missing revision review");
        Check(!(graph with { Grants = graph.Grants.SetItem(3, graph.Grants[3] with { MaximumUsd = .01m }) }).Within(0),
            "paid revision review");
        Check(!(graph with { QualifiedGrantExpiresAt = null }).Within(0), "missing grant expiry");
        Check(EngineeringStageGraph.RequiredSettlements("review-revision", false).SequenceEqual(
            new[] { "author", "review", "author-revision" }), "ordered predecessor settlements");
        break;
    case "writable-paths":
        foreach (var path in new[] { "tools/ConfluxorCli/Program.cs", "docs/getting-started/help.md",
                     "tests/independent/cli/test_help.py" })
            Check(GeneratedBuildPolicy.IsRemoteDeliveryPath(path), path);
        foreach (var path in new[] { "src/Confluxor.Worker/Workflows/DockerBuildBackend.cs",
                     "tools/ConfluxorCli/VerificationCheck.cs", "tests/Confluxor.Workflows.Tests/Program.cs",
                     "scripts/verify-v02.py" })
            Check(!GeneratedBuildPolicy.IsRemoteDeliveryPath(path), path);
        break;
    default: throw new ArgumentException("Unknown test case.");
}

static void Check(bool value, string label)
{
    if (!value) throw new InvalidOperationException(label);
}
"""


class QualifiedImportedStage(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        root = Path(__file__).resolve().parents[3]
        project = root / "src/Confluxor.Core/Confluxor.Core.csproj"
        cls.scratch = tempfile.TemporaryDirectory(prefix="confluxor-qualified-stage-")
        cls.addClassCleanup(cls.scratch.cleanup)
        target = Path(cls.scratch.name)
        (target / "Fixture.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
            '<Nullable>enable</Nullable></PropertyGroup><ItemGroup>'
            f'<ProjectReference Include="{escape(str(project))}" /></ItemGroup></Project>',
            encoding="utf-8",
        )
        (target / "Program.cs").write_text(PROGRAM, encoding="utf-8")
        cls.env = {**os.environ, "DOTNET_CLI_TELEMETRY_OPTOUT": "1"}
        subprocess.run(["dotnet", "build", "-m:1", "-v:q"], cwd=target, env=cls.env, check=True, timeout=90)
        cls.assembly = target / "bin/Debug/net10.0/Fixture.dll"

    def run_case(self, case):
        subprocess.run(["dotnet", self.assembly, case], env=self.env, check=True, timeout=30)

    def test_exact_settlement_binds_grant_request_and_output(self):
        self.run_case("bound-settlement")

    def test_zero_cost_graph_covers_both_review_rounds(self):
        self.run_case("whole-graph")

    def test_qualified_delivery_paths_exclude_verifiers_and_protected_checks(self):
        self.run_case("writable-paths")


if __name__ == "__main__":
    unittest.main()
