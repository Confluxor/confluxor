using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

var root = Directory.CreateTempSubdirectory("confluxor-subscription-window-");
try
{
    var start = DateTimeOffset.UtcNow;
    var clock = new FixtureClock(start);
    var workspace = Guid.NewGuid();
    var requester = Guid.NewGuid();
    var task = Guid.NewGuid();
    var scoped = new StepInputAuthority(new(workspace.ToString("D"), task.ToString("D"), "exact-revision"),
        requester, requester, []);
    var (subscription, run) = Routes("subscription", "included-fixture");
    var (metered, meteredRun) = Routes("metered", "metered-fixture");

    Require(subscription.Resolve(scoped, WorkflowMode.Analyze, run, null, start) is not null &&
        subscription.Bound(scoped, WorkflowMode.Analyze, run, null, null, "included-fixture", start) is not null,
        "A subscription window covering the complete request was refused.");
    Console.WriteLine("PASS exact entitlement window admits and binds the authorized run");

    clock.Now = start.AddSeconds(1);
    Require(subscription.Resolve(scoped, WorkflowMode.Analyze, run, null, clock.Now) is null &&
        subscription.Bound(scoped, WorkflowMode.Analyze, run, null, null, "included-fixture", clock.Now) is null &&
        subscription.AllowedEgress(scoped, WorkflowMode.Analyze, run, clock.Now).IsEmpty,
        "An entitlement expiring before the request deadline still authorized selection, binding or egress.");
    Console.WriteLine("PASS short entitlement window refuses selection, bound acquisition and egress");

    Require(metered.Resolve(scoped, WorkflowMode.Analyze, meteredRun, null, clock.Now) is not null &&
        metered.Bound(scoped, WorkflowMode.Analyze, meteredRun, null, null, "metered-fixture", clock.Now) is not null,
        "The subscription cutoff changed the independently bounded metered contract.");
    Console.WriteLine("PASS current metered route retains its distinct funding contract");

    Require(subscription.Resolve(scoped with { Requester = Guid.NewGuid() }, WorkflowMode.Analyze, run, null, start) is null &&
        subscription.Resolve(scoped, WorkflowMode.Analyze, Guid.NewGuid(), null, start) is null,
        "The exact entitlement window transferred authority to a different requester or run.");
    Console.WriteLine("PASS qualification and window do not grant a foreign requester or run");
    Console.WriteLine("Subscription admission window: 4 passed, 0 failed, 0 skipped.");

    (EngineeringGatewayRoutes Routes, Guid Run) Routes(string funding, string provider)
    {
        var fixture = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, provider), start, funding, provider: provider,
            change: evidence => evidence["statusExpiresAt"] = start.AddSeconds(30));
        var qualified = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
        var grant = new EngineeringRunGrant(Guid.NewGuid(), requester, task, "exact-revision", "Analyze",
            qualified.Route.ProviderId, qualified.Route.Model, qualified.Funding.ToString(), qualified.Recipient,
            qualified.EvidenceDigest, qualified.MaximumUsd, start.AddMinutes(1));
        return (new EngineeringGatewayRoutes(new([fixture.Evidence], [grant]), fixture.PublicKey, clock), grant.Run);
    }
}
finally { root.Delete(recursive: true); }

static void Require(bool condition, string error)
{
    if (!condition) throw new InvalidOperationException(error);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
