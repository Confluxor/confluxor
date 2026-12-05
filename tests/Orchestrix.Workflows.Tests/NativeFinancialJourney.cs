using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Workflows;

internal static partial class QualifiedCatalogJourney
{
    private static async Task NativeFinancialJourney(JsonObject template, string catalogFile, FixtureStore initial,
        Guid workspace, Guid task, Guid member, FileEngineeringCandidateStore artifacts)
    {
        foreach (var protocol in new[] { NativeInferenceRoute.Converse, NativeInferenceRoute.Responses })
        foreach (var scenario in new[] { "accepted", "wrong-authority", "lost-debit" })
        {
            using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var store = new FixtureStore { Now = initial.Now, Snapshot = initial.Snapshot };
            var clock = new FixtureClock(store.Now);
            var authority = await store.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task, member)!);
            string[] stringArrays = ["findings", "breakdown", "reproduction", "acceptance", "risks"];
            var schemaFields = stringArrays.ToDictionary(n => n, _ => (object)new { type = "array", items = new { type = "string" } });
            schemaFields["automationVersusAssistance"] = new { type = "string" };
            var output = new NativeOutputSchema("analysis", JsonSerializer.SerializeToElement(new { type = "object",
                properties = schemaFields, required = schemaFields.Keys.ToArray(), additionalProperties = false }));
            Check(output.Valid() && !output.Accepts("""{"findings":"different type"}"""), "strict native schema");
            var native = new NativeInferenceRoute("native-fixture", protocol, "test.model",
                protocol == NativeInferenceRoute.Converse ? "scoped-aws" : "api-key", 16384, 4096, 30,
                protocol == NativeInferenceRoute.Converse ? "us-east-1" : null, OutputSchema: output);
            var f = QualifiedGatewayFixture.Write(Path.Combine(Path.GetDirectoryName(catalogFile)!, "native-funding"),
                store.Now, provider: native.Id, model: native.Model, change: d =>
                {
                    d["version"] = 4;
                    d["contract"] = "bounded-native-inference-v1";
                    d["instrumentPublicKey"] = Convert.ToBase64String(issuer.ExportSubjectPublicKeyInfo());
                    d["native"] = JsonSerializer.SerializeToNode(native, QualifiedGateway.Json);
                });
            var service = QualifiedGateway.Load(f.Evidence, f.PublicKey, clock);
            var grant = new EngineeringRunGrant(Guid.NewGuid(), member, task, authority.Scope.Revision, "Analyze",
                native.Id, native.Model, service.Funding.ToString(), service.Recipient, service.EvidenceDigest,
                service.MaximumUsd, service.ExpiresAt);
            var config = (JsonObject)template.DeepClone();
            config["profile"] = StockEngineeringCatalog.QualifiedProfile;
            config["gateways"] = JsonSerializer.SerializeToNode(new EngineeringGatewaySettings([f.Evidence], [grant]),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            File.WriteAllText(catalogFile, config.ToJsonString());
            var catalog = StockEngineeringCatalog.Load(catalogFile, store, clock, f.PublicKey);
            await using var shipped = new ProviderRegistry();
            catalog.Register(shipped);
            var registered = shipped.ListEnabled().Single();
            int mandates = 0, effects = 0, lookups = 0;
            NativeInstrumentExecution.Intent? intent = null;
            string? fingerprint = null;
            var instrument = Convert.ToHexString(SHA256.HashData(Guid.NewGuid().ToByteArray()));
            HttpResponseMessage Signed<T>(T value)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
                var envelope = new QualifiedGateway.Envelope(1, "ES256", bytes, issuer.SignData(bytes, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
                return Json(envelope);
            }
            HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = new StringContent(
                JsonSerializer.Serialize(value, QualifiedGateway.Json), Encoding.UTF8, "application/json") };
            HttpMessageHandler FundingTransport() => new FinancialHandler(async (message, token) =>
            {
                Check(message.Headers.Authorization?.Parameter == "fixture", "isolated issuer credential");
                if (message.Method == HttpMethod.Post)
                {
                    mandates++;
                    var raw = await message.Content!.ReadAsByteArrayAsync(token);
                    intent = JsonSerializer.Deserialize<NativeInstrumentExecution.Intent>(raw, QualifiedGateway.Json)!;
                    fingerprint = Convert.ToHexString(SHA256.HashData(raw));
                    Check(intent.NativeEndpoint == native.Endpoint.AbsoluteUri && intent.Scope.Workspace == workspace &&
                        intent.Scope.WorkId == grant.Run && intent.PriceVersion == service.PriceVersion && intent.Maximum == 1m,
                        "native funding mandate scope");
                    string credential = protocol == NativeInferenceRoute.Converse ? JsonSerializer.Serialize(new
                        { provider = native.Id, endpoint = native.Endpoint.AbsoluteUri, identity = new BedrockSignedTransport.Credential(
                            "EXAMPLEONLY", "syntheticSecret", "syntheticSession", store.Now.AddMinutes(2)) }, QualifiedGateway.Json) :
                        JsonSerializer.Serialize(new { provider = native.Id, endpoint = native.Endpoint.AbsoluteUri, model = native.Model,
                            authentication = native.Authentication, token = "one-use-fixture", expiresAt = store.Now.AddMinutes(2) });
                    return Signed(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use",
                        scenario == "wrong-authority" ? new string('0', 64) : fingerprint,
                        instrument, store.Now, intent.Deadline, credential));
                }
                lookups++;
                Check(message.Method == HttpMethod.Get && message.RequestUri!.AbsolutePath.EndsWith(intent!.Scope.Dispatch.ToString("D")),
                    "read-only final charge lookup");
                return scenario == "lost-debit" ? new(HttpStatusCode.Accepted) :
                    Signed(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", fingerprint!, instrument, "metered",
                        service.PriceVersion, "USD", 0.25m, true));
            });
            HttpMessageHandler InferenceTransport(Uri uri) => new FinancialHandler(async (message, ct) =>
            {
                effects++;
                Check(uri == native.Endpoint && message.Method == HttpMethod.Post &&
                    (protocol == NativeInferenceRoute.Converse ? message.Headers.GetValues("Authorization").Single().StartsWith("AWS4-HMAC-SHA256")
                        : message.Headers.Authorization?.Parameter == "one-use-fixture"), "native credential at exact endpoint");
                using var document = JsonDocument.Parse(await message.Content!.ReadAsByteArrayAsync(ct));
                if (protocol == NativeInferenceRoute.Converse)
                    Check(document.RootElement.GetProperty("outputConfig").GetProperty("textFormat").GetProperty("structure")
                        .GetProperty("jsonSchema").GetProperty("name").GetString() == output.Name, "Converse structured contract");
                else
                    Check(document.RootElement.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean(),
                        "Responses structured contract");
                string input = protocol == NativeInferenceRoute.Converse ?
                    document.RootElement.GetProperty("messages")[0].GetProperty("content")[0].GetProperty("text").GetString()! :
                    document.RootElement.GetProperty("input")[0].GetProperty("content").GetString()!;
                Check(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))) == intent!.PromptSha256, "approved native input");
                string text = JsonSerializer.Serialize(new { findings = new[] { "Check boundary" }, breakdown = new[] { "Inspect comparison" },
                    reproduction = new[] { "Use lower bound" }, acceptance = new[] { "Accept lower endpoint" }, risks = new[] { "Upper bound" },
                    automationVersusAssistance = "Review findings" });
                return protocol == NativeInferenceRoute.Converse ?
                    Json(new { stopReason = "end_turn", usage = new { inputTokens = 5, outputTokens = 4, totalTokens = 9 },
                        output = new { message = new { role = "assistant", content = new[] { new { text } } } } }) :
                    Json(new { @object = "response", model = native.Model, status = "completed", output = new[] { new { type = "message",
                        role = "assistant", status = "completed", content = new[] { new { type = "output_text", text } } } },
                        usage = new { input_tokens = 5, output_tokens = 4, total_tokens = 9, input_tokens_details = new { cached_tokens = 0 } } });
            });
            await using var synthetic = new ProviderRegistry();
            synthetic.Register(registered.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(
                new GatewayInferenceProvider(service, registered.Capabilities, FundingTransport, () => f.Credential, InferenceTransport)),
                registered.MonetaryEvidence);
            await store.TransactAsync(tx =>
            {
                foreach (var resource in new[] { new ResourceKey(ResourceKind.ConcurrentExecutions), new(ResourceKind.OutputTokens),
                    new(ResourceKind.MonetarySpend, "USD") })
                    Check(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, native.Id, resource, 100000)).Status == SchedulingStatus.Applied,
                        "native provider resource");
                return true;
            });
            var engine = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), synthetic, catalog, catalog,
                clock, backend: catalog.Verifier, outputs: artifacts, generatedCandidates: artifacts);
            Check((await engine.SubmitAsync(workspace, task, member, grant.Run, WorkflowMode.Analyze, default)).Job?.State ==
                ScheduledState.AwaitingClarification, "native analysis admission");
            var question = store.Snapshot.Clarifications.Last(e => e.JobId == grant.Run);
            Check((await store.TransactAsync(tx => tx.AnswerQuestion(grant.Run, question.Version, question.Inputs.Authority.Scope, member,
                new Dictionary<string, string> { ["acceptance"] = "regression" }))).Status == SchedulingStatus.Applied, "native analysis clarification");
            await engine.ContinueAsync(workspace, task, member, grant.Run, default);
            var job = store.Snapshot.Jobs.Single(j => j.Work.Id == grant.Run);
            var holds = store.Snapshot.Reservations.Where(h => h.JobId == grant.Run && store.Snapshot.Accounts.Single(
                a => a.Definition.Id == h.AccountId).Definition.Resource.Kind == ResourceKind.MonetarySpend).ToArray();
            Check(mandates == 1 && effects == (scenario == "wrong-authority" ? 0 : 1) && lookups == effects,
                 $"native single effect {protocol}/{scenario}/{job.State}/{job.Reason}/{mandates}/{effects}/{lookups}");
            Check(holds.Length == 3 && (scenario == "accepted" ?
                job.State == ScheduledState.Completed && holds.All(h => h.Held == 0 && h.Actual == 0.25m) :
                job.State == ScheduledState.ReconciliationRequired && holds.All(h => h.Held == 1m)),
                "native financial outcome " + scenario + "/" + job.State);
            await engine.ContinueAsync(workspace, task, member, grant.Run, default);
            Check(mandates == 1 && effects == (scenario == "wrong-authority" ? 0 : 1), "native replay " + scenario);
        }
        Console.WriteLine("PASS 6 scheduled native financial scenarios across two wire protocols");
    }

    private sealed class FinancialHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token) => send(message, token);
    }
}
