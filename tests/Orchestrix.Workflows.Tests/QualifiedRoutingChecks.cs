using System.Text.Json.Nodes;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

internal static class QualifiedRoutingChecks
{
    internal static async Task RunAsync(JsonObject template, StepInputAuthority actor, Func<JsonObject, StockEngineeringCatalog> load)
    {
        var profile = (JsonObject)template.DeepClone();
        var gateway = profile["gateways"]!;
        var grants = gateway["runs"]!.AsArray();
        string run = Guid.NewGuid().ToString("D");
        foreach (var grant in grants)
        {
            grant!["run"] = run;
            grant["mode"] = "Analyze";
            grant["maximumRunUsd"] = 1;
        }
        foreach (var (priority, expected) in new[] { ("MaximumCost", "qualified-local"), ("Privacy","qualified-local"),
                     ("Local","qualified-local"), ("Provider","qualified-prepaid"), ("Weighted","qualified-local"),
                     ("Quality","qualified-local"), ("Latency","qualified-local") })
        {
            gateway["routing"] = new JsonObject { ["version"] = "test-policy", ["priority"] = priority,
                ["preferredProvider"] = "qualified-prepaid" };
            var plan = await load(profile).PrepareAsync(actor, WorkflowMode.Analyze, Guid.Parse(run), default);
            if (plan?.Work.ProviderId != expected) throw new Exception("Unexpected granted route for " + priority);
        }
        foreach (var grant in grants) grant!["minimumOutputTokens"] = 4097;
        if (await load(profile).PrepareAsync(actor, WorkflowMode.Analyze, Guid.Parse(run), default) != null)
            throw new Exception("Preferred route escaped minimum output requirement.");
        Console.WriteLine("Qualified routing: 8 scenarios passed.");
    }
}
