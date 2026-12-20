using System.Reflection;
using System.Text.Json;
using Confluxor.Core.Scheduling;

if (args.Length != 2) throw new ArgumentException("policy and SQL output required");
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
var policy = JsonSerializer.Deserialize<PersonalOutputAdmission>(File.ReadAllBytes(args[0]), options)
    ?? throw new InvalidDataException("Invalid policy");
if (!policy.Valid || policy.Quarantines is not { Length: >= 8 and <= 10 })
    throw new InvalidDataException("Mixed-history policy invalid");
var method = Assembly.Load("ConfluxorHost")
    .GetType("Confluxor.Host.MacLocalPostgreSql", true)!
    .GetMethod("MixedSubscriptionHistory", BindingFlags.NonPublic | BindingFlags.Static)
    ?? throw new MissingMethodException("MixedSubscriptionHistory");
var guard = (string?)method.Invoke(null, [policy.Provider, policy.Owner, policy.Workspace,
    policy.Quarantines.Take(5).ToArray(), policy]) ?? throw new InvalidDataException("No guard");
File.WriteAllText(args[1], "DO $guard$ BEGIN\n" + guard + "\nEND $guard$;\n");
Console.WriteLine("guard generated for " + policy.Quarantines.Length + " retained operations");
