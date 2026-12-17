"""Exercise private subscription with a real scheduler and controlled sender receipts."""
import importlib.util
import json
from pathlib import Path
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location(
    "mixed_fixture", Path(__file__).with_name("test_mixed_imported_funding.py"))
mixed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mixed)
funded, local = mixed.funded, mixed.local


class PersonalRuntime(mixed.MixedRuntime):
    @classmethod
    def prepare(cls, case):
        # Every credential comes from this fixture's generated loopback origins.
        driver = funded.DRIVER.replace(
            'var catalog = StockEngineeringCatalog.Load', '''
var receiverDirectory = Path.Combine(Management("LOCAL_SOURCE_ARTIFACT_DIR"), "fixture-receiver-epoch");
Directory.CreateDirectory(receiverDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
using (PosixPrivateStorage.OpenLockFile(receiverDirectory, "rotation.lock")) { }
string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
string Protect(string name, byte[] bytes)
{
    var path = Path.Combine(receiverDirectory, name);
    File.WriteAllBytes(path, bytes);
    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    return path;
}
var versions = Path.Combine(receiverDirectory, "versions.json");
var marker = Path.Combine(receiverDirectory, "credential-epoch.json");
if (!File.Exists(marker))
{
var credentialRoutes = new List<object>();
foreach (var receiverJson in JsonSerializer.Deserialize<string[]>(Env("FIXTURE_RECEIVER_TOKENS"))!)
{
    using var input = JsonDocument.Parse(receiverJson);
    string Field(string name) => input.RootElement.GetProperty(name).GetString()!;
    string provider = Field("provider"), endpoint = Field("endpoint"), certificate = Field("certificateSha256");
    Require(new Uri(endpoint).IsLoopback && Field("token") == "qualified-fixture-token", "synthetic receiver only");
    var binding = QualifiedGateway.CredentialBinding(provider, endpoint, certificate);
    var credentialVersion = Guid.NewGuid();
    using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(receiverJson));
    var commitment = ProviderCredentialVersion.Stage(receiverDirectory, credentialVersion, stream);
    credentialRoutes.Add(new { provider, model = "fixture-model-v1", binding, credentialVersion, commitment });
}
var versionBytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, routes = credentialRoutes });
Protect("versions.json", versionBytes);
var markerBytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, generation = 1, phase = "active",
    artifacts = new { provider = Digest(versionBytes) } });
Protect("credential-epoch.json", markerBytes);
}
var epoch = CredentialEpochFence.LoadProviderOnly(marker, Digest(File.ReadAllBytes(marker)));
var custody = new ProviderEpochCredentials(epoch, versions, receiverDirectory);
var catalog = StockEngineeringCatalog.Load''').replace(
            'Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"));',
            'Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"), credentialEpoch: epoch.Current, personalInstallation: true);'
        ).replace('catalog.Register(registry, null, artifacts, store,',
                  'catalog.Register(registry, custody, artifacts, store,').replace(
            '    Require(completed is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Completed },', '''
    if (Environment.GetEnvironmentVariable("FIXTURE_EXPECT_DENIAL") == "1")
    {
        Require(await catalog.ReadLocalVerifiedBuildAsync(intent, ct) is null, "denied reviewer cannot produce reviewed export");
        var deniedGraph = await workflow.ReadGraphAsync(workspaceId, intent.Task, actor, intent.Run, ct)
            ?? throw new InvalidOperationException("read denied graph");
        Console.WriteLine(JsonSerializer.Serialize(deniedGraph));
        return 74;
    }
    Require(completed is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Completed },''')
        with patch.object(funded, "DRIVER", "using System.Collections.Generic;\nusing Confluxor.Worker.Inference;\n" + driver):
            super().prepare(case)


class PersonalSubscriptionWorkflow(mixed.MixedImportedBuild):
    Runtime = PersonalRuntime
    test_mixed_revision_and_restart = None

    def accepting_sender(self, funding, provider, calls, failures):
        if funding != "Subscription" or not getattr(self, "expect_denial", False):
            return super().accepting_sender(funding, provider, calls, failures)
        server = mixed.ThreadingHTTPServer

        def rate_limited(address, handler):
            class Denied(handler):
                def do_POST(receiver):
                    raw = receiver.rfile.read(int(receiver.headers["Content-Length"]))
                    permit = json.loads(raw)
                    binding = permit["dispatchBinding"]
                    dispatch = binding["dispatch"]
                    self.assertTrue(binding["personalProviderManagedSubscription"])
                    self.assertEqual(provider, binding["provider"])
                    self.assertEqual("Bearer qualified-fixture-token", receiver.headers["Authorization"])
                    calls.append(dispatch)
                    body = json.dumps(dict(dispatch=dispatch, permitSha256=mixed.wire.digest(raw),
                                           status=11, text=None, usage=None)).encode()
                    receiver.send_response(200)
                    receiver.send_header("Content-Type", "application/json")
                    receiver.send_header("Content-Length", str(len(body)))
                    receiver.end_headers()
                    receiver.wfile.write(body)

            return server(address, Denied)

        self.denied_calls = calls
        with patch.object(mixed, "ThreadingHTTPServer", rate_limited):
            return super().accepting_sender(funding, provider, calls, failures)

    def funded_qualification(self, funding, provider, endpoint, der):
        env, evidence, expires = super().funded_qualification(funding, provider, endpoint, der)
        if funding != "Subscription":
            return env, evidence, expires
        payload = json.loads(local.base64.b64decode(json.loads(evidence.read_bytes())["payload"]))
        del payload["entitlement"]
        payload["enforcement"] = "provider-managed-personal"
        signed = json.dumps(payload).encode()
        digest = mixed.wire.digest(signed)
        evidence = evidence.with_name("personal-qualification.json")
        mixed.journey._local_policy(evidence, self.envelope(self.local / "qualifier.pem", signed))
        inventory = Path(env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"])
        records = json.loads(inventory.read_bytes())
        records["qualifications"][0]["gatewayQualificationSha256"] = digest.lower()
        inventory = inventory.with_name("personal-model.json")
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE"] = str(inventory)
        env["CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256"] = mixed.journey._local_policy(inventory, records)
        env["qualificationDigest"] = digest
        return env, evidence, expires

    def exercise(self, revise):
        command = self.runtime.command
        readbacks = []

        def track(*args, **kwargs):
            if len(args) >= 3 and args[0] == "dotnet" and args[2] in ("execute", "resume", "export"):
                env = dict(kwargs["env"])
                for key in list(env):
                    if key.startswith("CONFLUXOR_GATEWAY_TOKEN_"):
                        tokens = json.loads(env.get("FIXTURE_RECEIVER_TOKENS", "[]"))
                        env["FIXTURE_RECEIVER_TOKENS"] = json.dumps(tokens + [env.pop(key)])
                kwargs["env"] = env
                if getattr(self, "expect_denial", False):
                    env["FIXTURE_EXPECT_DENIAL"] = "1"
                result = command(*args, **kwargs)
                if args[2] == "resume" and getattr(self, "expect_denial", False):
                    self.assertEqual(74, result.returncode)
                    graph = json.loads(result.stdout.splitlines()[-1])
                    stage = next(stage for stage in graph["Stages"] if stage["Role"] == "review")
                    self.assertEqual("ProviderManaged", stage["BillingState"])
                    self.assertFalse(stage["OutcomeVerified"])
                    self.assertIsNone(stage["Settlement"])
                    self.assertEqual(2, len(self.denied_calls))
                    self.assertEqual(74, command(*args, **kwargs).returncode)
                    self.assertEqual(2, len(self.denied_calls))
                    self.assertNotEqual(0, command(*args[:2], "export", *args[3:], **kwargs).returncode)
                    raise ReviewDenied
                if args[2] in ("resume", "export") and result.returncode == 0:
                    readbacks.append(next(json.loads(line) for line in result.stdout.splitlines() if line.startswith("{")))
                return result
            return command(*args, **kwargs)

        with patch.object(self.runtime, "command", track):
            super().exercise(revise)
        self.assertEqual(2, len(readbacks))
        for graph in readbacks:
            roles = {stage["Role"]: stage for stage in graph["Stages"]}
            for role in ("review", "review-revision") if revise else ("review",):
                stage = roles[role]
                self.assertEqual("ProviderManaged", stage.get("BillingState"))
                self.assertEqual("provider-managed-personal", stage.get("PrivatePolicy"))
                self.assertTrue(stage.get("OutcomeVerified"))
                self.assertTrue(stage["TerminalConfirmed"])
                self.assertFalse(stage["BillingFinal"])
                self.assertEqual(stage["Dispatch"], stage["ProviderRequest"])
                self.assertEqual(500, stage["ObservedInputTokens"])
                self.assertEqual(160, stage["ObservedOutputTokens"])
                self.assertIsNone(stage["Settlement"])
                self.assertIsNone(stage["SettledAt"])
                self.assertFalse(any(row["Kind"] == "UsageCredits" for row in stage["Resources"]))


class PersonalFirstPass(PersonalSubscriptionWorkflow):
    def test_first_pass(self):
        self.exercise(False)


class PersonalRevision(PersonalSubscriptionWorkflow):
    def test_revision(self):
        self.exercise(True)


class PersonalDenial(PersonalSubscriptionWorkflow):
    def test_rate_limited_review_refuses_export_and_replay(self):
        self.expect_denial = True
        with self.assertRaises(ReviewDenied):
            self.exercise(False)


class ReviewDenied(Exception):
    pass


if __name__ == "__main__":
    unittest.main(defaultTest=("PersonalFirstPass", "PersonalRevision", "PersonalDenial"))
