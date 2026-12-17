using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;

var options = new JsonSerializerOptions { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
var binding = new ProviderDispatchBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
    "fixture", "fixture-small", ExecutionFunding.Subscription, new string('A', 64), null,
    "r1", new string('B', 64));
var checkpoint = new ClarificationEvent(Guid.NewGuid(), binding.Job, 1,
    ClarificationEventKind.Dispatched, DateTimeOffset.UnixEpoch, null, null!, []);
var strict = JsonSerializer.SerializeToNode(checkpoint with { ProviderDispatch = binding }, options)!.AsObject();
var personalBinding = binding with { PersonalProviderManagedSubscription = true };
var personal = JsonSerializer.SerializeToNode(checkpoint with { ProviderDispatch = personalBinding }, options)!.AsObject();
Check(JsonNode.DeepEquals(strict["ProviderDispatch"], personal["ProviderDispatch"]) &&
    !strict.ContainsKey("PersonalProviderManagedSubscription") &&
    personal["PersonalProviderManagedSubscription"]!.GetValue<bool>(),
    "SQL sees the unchanged binding and only the personal checkpoint carries the policy");
Check(strict.Deserialize<ClarificationEvent>(options)!.ProviderDispatch == binding,
    "historical strict checkpoint reloads the legacy binding");
Check(personal.Deserialize<ClarificationEvent>(options)!.ProviderDispatch == personalBinding,
    "native sender reloads and compares the complete personal binding");

// PostgreSQL jsonb may reorder object keys.
var reversed = new JsonObject(personal.Reverse().Select(item =>
    KeyValuePair.Create(item.Key, item.Value?.DeepClone())));
Check(reversed.Deserialize<ClarificationEvent>(options)!.ProviderDispatch == personalBinding,
    "personal authority survives reordered checkpoint fields");

var taggedBinding = strict.DeepClone().AsObject();
taggedBinding["ProviderDispatch"] = JsonSerializer.SerializeToNode(personalBinding, options);
var recovered = taggedBinding.Deserialize<ClarificationEvent>(options)!;
Check(recovered.ProviderDispatch == personalBinding &&
    JsonNode.DeepEquals(personal, JsonSerializer.SerializeToNode(recovered, options)),
    "a previously tagged binding reloads and writes the canonical checkpoint shape");
Check((recovered with { ProviderDispatch = binding }).ProviderDispatch == binding,
    "replacing a personal binding with a strict binding clears the policy");

static void Check(bool passed, string description)
{
    if (!passed) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}
