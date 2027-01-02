using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Worker.Inference;
using static Confluxor.Worker.Inference.SenderProof;

// Synthetic values only: no installation, credential, provider or network is used.
var start = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
long t0 = start.ToUnixTimeMilliseconds();
const long Second = 1000, Day = 86_400_000;
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var binding = new Binding(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), null, Hex('A'), Hex('B'), "gpt-synthetic",
    "https://provider.example.invalid/v1/responses", Hex('C'), Hex('D'), Hex('E'), Hex('F'));
var call = new Call(Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"), Hex('1'), t0 + 900 * Second);
// A P-256 public key written with explicit curve parameters instead of the curve's name.
const string ExplicitP256 = "MIIBSzCCAQMGByqGSM49AgEwgfcCAQEwLAYHKoZIzj0BAQIhAP////8AAAABAAAAAAAAAAAAAAAA////////////////MFsEIP////8AAAABAAAAAAAAAAAAAAAA///////////////8BCBaxjXYqjqT57PrvVV2mIa8ZR0GsMxTsPY7zjw+J9JgSwMVAMSdNgiG5wSTamZ44ROdJreBn36QBEEEaxfR8uEsQkf4vOblY6RA8ncDfYEt6zOg9KE5RdiYwpZP40Li/hp/m47n60p8D54WK84zV2sxXs7LtkBoN79R9QIhAP////8AAAAA//////////+85vqtpxeehPO5ysL8YyVRAgEBA0IABCr42ZuYqPWK6EFJMcSJTPpyupDR2OEClKmgsnrtZth/jTD52rF9PV/doXD6vFBBmI4241vgrS645s20x6S+y+c=";
var failures = 0;
var passed = 0;

Check("a current proof from the pinned guard is accepted", () =>
    Is(Verifier(out _).Verify(Signed(General())), Refusal.None));
Check("without trust configuration every proof is refused", () =>
{
    var disabled = new SenderProofVerifier(null, new TestClock(start));
    Is(disabled.Verify(Signed(General())), Refusal.Disabled);
    True(disabled.StartCall(call) is null);
});
Check("a trust configuration with a wrong key pin or key type is refused", () =>
{
    var spki = key.ExportSubjectPublicKeyInfo();
    Throws<InvalidDataException>(() => new SenderProofVerifier(new(spki, Hex('0'), binding), new TestClock(start)));
    using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
    var wrong = p384.ExportSubjectPublicKeyInfo();
    Throws<InvalidDataException>(() => new SenderProofVerifier(new(wrong, Digest(wrong), binding), new TestClock(start)));
    byte[] trailing = [.. spki, 0];
    Throws<InvalidDataException>(() => new SenderProofVerifier(new(trailing, Digest(trailing), binding), new TestClock(start)));
});
Check("a proof signed with another key is refused", () =>
    Is(Verifier(out _).Verify(Sign(General(), otherKey)), Refusal.Signature));
Check("an altered payload or signature is refused", () =>
{
    var envelope = JsonNode.Parse(Signed(General()))!;
    var signature = envelope["signature"]!.GetValue<string>();
    envelope["payload"] = Convert.ToBase64String(Encode(General() with { Sequence = 2 }));
    Is(Verifier(out _).Verify(Bytes(envelope)), Refusal.Signature);
    envelope = JsonNode.Parse(Signed(General()))!;
    var changed = Convert.FromBase64String(signature);
    changed[10] ^= 1;
    envelope["signature"] = Convert.ToBase64String(changed);
    Is(Verifier(out _).Verify(Bytes(envelope)), Refusal.Signature);
});
Check("a proof for any other binding value is refused", () =>
{
    Binding[] others =
    [
        binding with { Deployment = Guid.NewGuid() }, binding with { Profile = "second" },
        binding with { RouteSha256 = Hex('0') }, binding with { AccountSha256 = Hex('0') },
        binding with { Model = "gpt-other" }, binding with { Destination = "https://other.example.invalid/v1/responses" },
        binding with { GuardSha256 = Hex('0') }, binding with { SenderSha256 = Hex('0') },
        binding with { TlsHelperSha256 = Hex('0') }, binding with { NetworkLimitSha256 = Hex('0') }
    ];
    True(others.Length == typeof(Binding).GetConstructors()[0].GetParameters().Length);
    foreach (var other in others)
        Is(Verifier(out _).Verify(Signed(General() with { Binding = other })), Refusal.Binding);
});
Check("a proof lasts at most 60 seconds", () =>
{
    Is(Verifier(out _).Verify(Forged(General() with { ExpiresUnixMs = t0 + 60 * Second + 1 })), Refusal.Duration);
    Is(Verifier(out _).Verify(Forged(General() with { ExpiresUnixMs = t0 })), Refusal.Duration);
    Is(Verifier(out _).Verify(Forged(General() with { ExpiresUnixMs = t0 - 1 })), Refusal.Duration);
});
Check("a proof is refused from its expiry onwards", () =>
{
    var verifier = Verifier(out var clock);
    clock.Set(start.AddSeconds(60).AddMilliseconds(-1));
    Is(verifier.Verify(Signed(General())), Refusal.None);
    clock.Set(start.AddSeconds(60));
    Is(verifier.Verify(Signed(General())), Refusal.Expired);
});
Check("a proof or confirmation from the future is refused", () =>
{
    var verifier = Verifier(out var clock);
    clock.Set(start.AddMilliseconds(-1));
    Is(verifier.Verify(Signed(General())), Refusal.NotYetValid);
    Is(Verifier(out _).Verify(Forged(General() with { OwnerConfirmedUnixMs = t0 + 1 })), Refusal.NotYetValid);
});
Check("the owner's confirmation counts for 30 days", () =>
{
    Is(Verifier(out _).Verify(Signed(General() with { OwnerConfirmedUnixMs = t0 - 30 * Day })), Refusal.None);
    Is(Verifier(out _).Verify(Forged(General() with { OwnerConfirmedUnixMs = t0 - 30 * Day - 1 })), Refusal.OwnerConfirmation);
});
Check("an older proof is refused after a newer one", () =>
{
    var verifier = Verifier(out _);
    var newer = Signed(General() with { Sequence = 5 });
    Is(verifier.Verify(newer), Refusal.None);
    Is(verifier.Verify(newer), Refusal.None);
    Is(verifier.Verify(Signed(General() with { Sequence = 4 })), Refusal.Sequence);
    Is(verifier.Verify(Signed(General() with { Sequence = 5, OwnerConfirmedUnixMs = t0 - 2 })), Refusal.Sequence);
    Is(verifier.Verify(Signed(General() with { Sequence = 6 })), Refusal.None);
});
Check("a refused proof does not advance the sequence", () =>
{
    var verifier = Verifier(out _);
    Is(verifier.Verify(Signed(General() with { Sequence = 9, Binding = binding with { Model = "gpt-other" } })), Refusal.Binding);
    Is(verifier.Verify(Signed(General() with { Sequence = 1 })), Refusal.None);
});
Check("malformed envelopes are refused", () =>
{
    var good = Encoding.UTF8.GetString(Signed(General()));
    string[] bad =
    [
        "", "null", "[]", "{}", "not json", good + "{}", good[..^1], good.Replace("\"version\":1", "\"version\":2"),
        good.Replace("ES256", "ES384"), good.Replace("ES256", "none"), good[..^1] + ",\"extra\":1}",
        good[..^1] + ",\"version\":1}", good.Replace("\"signature\":\"", "\"signature\":\"!"), good + new string(' ', 4096)
    ];
    foreach (var text in bad)
        Is(Verifier(out _).Verify(Encoding.UTF8.GetBytes(text)), Refusal.Malformed);
    var shortSignature = JsonNode.Parse(good)!;
    shortSignature["signature"] = Convert.ToBase64String(new byte[63]);
    Is(Verifier(out _).Verify(Bytes(shortSignature)), Refusal.Malformed);
});
Check("a correctly signed payload in another form is refused", () =>
{
    var good = Encoding.UTF8.GetString(Encode(General()));
    string[] bad =
    [
        good.Replace("confluxor-personal-sender-proof-v1", "exclusive-provider-send-v1"),
        good.Replace("{\"version\":1", "{\"version\":2"), good + " ", " " + good, good[..^1] + ",\"extra\":1}",
        good.Replace(",\"call\":null", ""), good.Replace("\"profile\":null,", ""), good.Replace("\"sequence\":1,", "\"sequence\":1,\"sequence\":1,"),
        good.Replace("\"sequence\":1,", "\"sequence\":0,"), good.Replace("\"sequence\":1,", "\"sequence\":9007199254740992,"),
        good.Replace($"\"observedUnixMs\":{t0}", "\"observedUnixMs\":-9223372036854775808"),
        good.Replace("gpt-synthetic", "\\ud800"), good.Replace("gpt-synthetic", "gpt\\u002dsynthetic"),
        good.Replace(Hex('A'), Hex('A').ToLowerInvariant()), good.Replace(Hex('A'), Hex('A')[..63]),
        good.Replace("gpt-synthetic", ""), good.Replace("gpt-synthetic", "gpt synthetic"),
        good.Replace("https://provider", "http://provider"), good.Replace("/v1/responses", "/v1/responses?x=1"),
        good.Replace("https://provider", "https://user@provider"), good.Replace("/v1/responses", "/v1/responses#x"),
        good.Replace("\"profile\":null", "\"profile\":\"Bad Profile\""),
        good.Replace("0f8fad5b-d9cb-469f-a165-70867728950e", Guid.Empty.ToString("D")),
        good.Replace("{\"version\":1,\"purpose\":\"confluxor-personal-sender-proof-v1\"", "{\"purpose\":\"confluxor-personal-sender-proof-v1\",\"version\":1")
    ];
    foreach (var text in bad)
    {
        True(text != good);
        Is(Verifier(out _).Verify(Seal(Encoding.UTF8.GetBytes(text))), Refusal.Malformed);
    }
});
Check("the signer refuses what the verifier would refuse", () =>
{
    Throws<ArgumentException>(() => Signed(General() with { ExpiresUnixMs = t0 + 60 * Second + 1 }));
    Throws<ArgumentException>(() => Signed(General() with { Sequence = 0 }));
    Throws<ArgumentException>(() => Signed(General() with { Purpose = "other" }));
    Throws<ArgumentException>(() => Signed(ForCall(2, 0) with { ExpiresUnixMs = t0 + 30 * Second, Call = call with { PermitDeadlineUnixMs = t0 + 20 * Second } }));
    Throws<ArgumentException>(() => Signed(General() with { OwnerConfirmedUnixMs = t0 + 60 * Second }));
    Throws<ArgumentException>(() => Signed(General() with { OwnerConfirmedUnixMs = t0 - 30 * Day - 1 }));
    using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
    Throws<ArgumentException>(() => Sign(General(), p384));
});
Check("the largest allowed values fit the size limits", () =>
{
    var large = binding with { Profile = new string('p', 32), Model = new string('m', 128),
        Destination = "https://provider.example.invalid/" + new string('d', 256 - "https://provider.example.invalid/".Length) };
    var verifier = new SenderProofVerifier(Trust(large), new TestClock(start));
    Is(verifier.Verify(Signed(General() with { Binding = large, Sequence = 9007199254740991 })), Refusal.None);
    True(Encode(ForCall(9007199254740991, 0) with { Binding = large }).Length <= 2048);
});

Check("a call proof cannot start a call", () =>
    Is(Verifier(out _).Verify(Signed(ForCall(1, 0))), Refusal.Call));
Check("a call starts only on a current general proof", () =>
{
    var verifier = Verifier(out var clock);
    True(verifier.StartCall(call) is null);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    clock.Set(start.AddSeconds(60));
    True(verifier.StartCall(call) is null);
});
Check("a call needs a usable permit of at most 900 seconds", () =>
{
    var verifier = Verifier(out _);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    True(verifier.StartCall(call) is { Current: true });
    True(verifier.StartCall(call with { Dispatch = Guid.Empty }) is null);
    True(verifier.StartCall(call with { PermitSha256 = "short" }) is null);
    // Each with its own dispatch, so that only the deadline can be the reason.
    True(verifier.StartCall(call with { Dispatch = Guid.NewGuid(), PermitDeadlineUnixMs = t0 }) is null);
    True(verifier.StartCall(call with { Dispatch = Guid.NewGuid(), PermitDeadlineUnixMs = t0 + 900 * Second + 1 }) is null);
});
Check("renewals carry a call to its deadline and no further", () =>
{
    var active = Started(out var clock);
    for (var second = 30; second < 900; second += 30)
    {
        clock.Set(start.AddSeconds(second));
        True(active.Current);
        Is(active.Renew(Signed(ForCall(second, second))), Refusal.None);
    }
    clock.Set(start.AddSeconds(900).AddMilliseconds(-1));
    True(active.Current);
    clock.Set(start.AddSeconds(900));
    True(!active.Current);
    Is(active.Renew(Signed(ForCall(2000, 899))), Refusal.Lapsed);
});
Check("a call ends at a permit deadline inside its first proof", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    var active = verifier.StartCall(call with { PermitDeadlineUnixMs = t0 + 20 * Second })!;
    clock.Set(start.AddSeconds(20).AddMilliseconds(-1));
    True(active.Current);
    clock.Set(start.AddSeconds(20));
    True(!active.Current);
});
Check("a call stops when no renewal arrives and cannot be revived", () =>
{
    var active = Started(out var clock);
    clock.Set(start.AddSeconds(60).AddMilliseconds(-1));
    True(active.Current);
    clock.Set(start.AddSeconds(60));
    True(!active.Current);
    Is(active.Renew(Signed(ForCall(2, 60))), Refusal.Lapsed);
    clock.Set(start.AddSeconds(59));
    True(!active.Current);
    Is(active.Renew(Signed(ForCall(2, 59))), Refusal.Lapsed);
});
Check("moving the clock back does not lengthen a call without renewals", () =>
{
    foreach (var shown in new[] { start.AddMilliseconds(-1), start, start.AddSeconds(5) })
    {
        var active = Started(out var clock);
        clock.Pass(59, shown);
        True(active.Current);
        clock.Pass(1, shown);
        True(!active.Current);
        Is(active.Renew(Signed(ForCall(2, 5))), Refusal.Lapsed);
    }
});
Check("moving the clock back does not lengthen a renewed call beyond its permit", () =>
{
    var active = Started(out var clock);
    for (var second = 30; second < 900; second += 30)
    {
        clock.Set(start.AddSeconds(second));
        Is(active.Renew(Signed(ForCall(second, second))), Refusal.None);
    }
    clock.Pass(29, start.AddSeconds(850));
    True(active.Current);
    clock.Pass(1, start.AddSeconds(850));
    True(!active.Current);
});
Check("a renewal that already expired is refused after the clock moves back", () =>
{
    var active = Started(out var clock);
    clock.Pass(50, start.AddSeconds(10));
    Is(active.Renew(Forged(ForCall(2, 1) with { ExpiresUnixMs = t0 + 45 * Second })), Refusal.Expired);
});
Check("moving the clock back does not lengthen a general proof", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    clock.Pass(59, start);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    clock.Pass(1, start);
    Is(verifier.Verify(Signed(General())), Refusal.Expired);
    Is(verifier.Verify(Signed(General() with { Sequence = 2 })), Refusal.Expired);
    True(verifier.StartCall(call) is null);
});
Check("reading a proof very often does not lengthen it", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    var active = verifier.StartCall(call)!;
    clock.Pass(59.995, start);
    for (var read = 0; read < 5; read++)
    {
        Is(verifier.Verify(Signed(General())), Refusal.None);
        True(active.Current);
        clock.Pass(0.0009, start);
    }
    clock.Pass(0.0009, start);
    Is(verifier.Verify(Signed(General())), Refusal.Expired);
    True(!active.Current);
});
Check("a corrected clock does not block later proofs", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    clock.Pass(3600, start.AddSeconds(100));
    Is(verifier.Verify(Signed(General() with { Sequence = 2, ObservedUnixMs = t0 + 100 * Second,
        ExpiresUnixMs = t0 + 160 * Second })), Refusal.None);
    True(verifier.StartCall(call) is { Current: true });
});
Check("a clock that was an hour ahead does not block new proofs once it is corrected", () =>
{
    Payload At(long sequence, long second) => General() with { Sequence = sequence, ObservedUnixMs = t0 + second * Second,
        ExpiresUnixMs = t0 + (second + 60) * Second };
    var verifier = Verifier(out var clock);
    clock.Set(start.AddHours(1));
    var ahead = Signed(At(5, 3600));
    Is(verifier.Verify(ahead), Refusal.None);
    clock.Pass(20, start.AddSeconds(20));

    // The next real check carries the corrected time and starts calls at once.
    var corrected = Signed(At(6, 20));
    Is(verifier.Verify(corrected), Refusal.None);
    True(verifier.StartCall(call) is { Current: true });

    // Nothing older comes back, neither now nor when the clock shows that hour again.
    Is(verifier.Verify(Signed(At(4, 20))), Refusal.Sequence);
    Is(verifier.Verify(ahead), Refusal.NotYetValid);
    clock.Pass(60, start.AddSeconds(20));
    Is(verifier.Verify(corrected), Refusal.Expired);
    clock.Set(start.AddHours(1).AddSeconds(1));
    Is(verifier.Verify(ahead), Refusal.Sequence);
});
Check("an expired proof stays expired when the clock is corrected", () =>
{
    var verifier = Verifier(out var clock);
    var first = Signed(General());
    Is(verifier.Verify(first), Refusal.None);
    clock.Pass(61, start.AddSeconds(1));
    Is(verifier.Verify(first), Refusal.Expired);
    True(verifier.StartCall(call) is null);
    Is(verifier.Verify(Signed(General() with { Sequence = 2, ObservedUnixMs = t0 - 5 * Second,
        ExpiresUnixMs = t0 + 1 * Second })), Refusal.Expired);
});
Check("a corrected clock does not lengthen a running call", () =>
{
    var active = Started(out var clock);
    clock.Pass(30, start.AddSeconds(-10));
    Is(active.Renew(Signed(ForCall(2, -10))), Refusal.None);
    clock.Pass(19, start.AddSeconds(9));
    True(active.Current);
    clock.Pass(1, start.AddSeconds(10));
    True(!active.Current);
});
Check("a proof that was seen expired stays expired after the clock is set back", () =>
{
    foreach (var look in new Action<SenderProofVerifier>[]
    {
        verifier => Is(verifier.Verify(Signed(General())), Refusal.Expired),
        verifier => True(verifier.StartCall(call) is null),
        verifier => Is(verifier.Verify(Sign(General(), otherKey)), Refusal.Signature)
    })
    {
        var verifier = Verifier(out var clock);
        Is(verifier.Verify(Signed(General())), Refusal.None);
        clock.Jump(start.AddSeconds(60));
        look(verifier);
        clock.Jump(start.AddSeconds(1));
        Is(verifier.Verify(Signed(General())), Refusal.Expired);
        True(verifier.StartCall(call) is null);
    }
});
Check("a proof that was first read after its end stays expired after the clock is set back", () =>
{
    var verifier = Verifier(out var clock);
    clock.Jump(start.AddSeconds(60));
    Is(verifier.Verify(Signed(General() with { Sequence = 3 })), Refusal.Expired);
    Is(verifier.Verify(Signed(ForCall(9, 0))), Refusal.Expired); // Its number says nothing about general proofs.
    clock.Jump(start.AddSeconds(1));
    Is(verifier.Verify(Signed(General() with { Sequence = 3 })), Refusal.Expired);
    Is(verifier.Verify(Signed(General() with { Sequence = 2 })), Refusal.Expired);
    Is(verifier.Verify(Signed(General() with { Sequence = 4 })), Refusal.None);
});
Check("sleep that was noticed still counts after the clock is set back", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    var active = verifier.StartCall(call)!;
    clock.Jump(start.AddSeconds(50));
    Is(verifier.Verify(Signed(General())), Refusal.None);
    True(active.Current);
    clock.Pass(9, start.AddSeconds(1));
    Is(verifier.Verify(Signed(General())), Refusal.None);
    True(active.Current);
    var late = verifier.StartCall(call with { Dispatch = Guid.NewGuid() })!;
    clock.Pass(1, start.AddSeconds(2));
    Is(verifier.Verify(Signed(General())), Refusal.Expired);
    True(!active.Current);
    True(!late.Current);
});
Check("many proofs from one ChatGPT check do not lengthen it", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    clock.Pass(59.995, start);
    for (var sequence = 2; sequence < 7; sequence++)
    {
        Is(verifier.Verify(Signed(General() with { Sequence = sequence })), Refusal.None);
        clock.Pass(0.0009, start);
    }
    clock.Pass(0.0009, start);
    Is(verifier.Verify(Signed(General() with { Sequence = 7 })), Refusal.Expired);
});
Check("time that passes in sleep ends a proof and a call", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    var active = verifier.StartCall(call)!;
    clock.Jump(start.AddSeconds(60));
    Is(verifier.Verify(Signed(General())), Refusal.Expired);
    True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is null);
    True(!active.Current);
});
Check("a call that ended in a clock jump stays ended when the clock is corrected", () =>
{
    var active = Started(out var clock);
    clock.Jump(start.AddSeconds(60));
    True(!active.Current);
    clock.Jump(start.AddSeconds(1));
    True(!active.Current);
    Is(active.Renew(Signed(ForCall(2, 1))), Refusal.Lapsed);
});
Check("a call cannot start or continue on a confirmation that became too old", () =>
{
    var old = General() with { OwnerConfirmedUnixMs = t0 - 30 * Day };
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(old)), Refusal.None);
    var active = verifier.StartCall(call)!;
    True(active.Current);
    clock.Set(start.AddMilliseconds(1));
    True(!active.Current);
    True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is null);
});
Check("the same dispatch cannot start twice", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    True(verifier.StartCall(call) is not null);
    True(verifier.StartCall(call) is null);
    clock.Set(start.AddSeconds(70));
    Is(verifier.Verify(Signed(General() with { Sequence = 2, ObservedUnixMs = t0 + 70 * Second,
        ExpiresUnixMs = t0 + 130 * Second })), Refusal.None);
    True(verifier.StartCall(call) is null);
    True(verifier.StartCall(call with { PermitSha256 = Hex('2') }) is null);
    True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is not null);
});
Check("the same dispatch cannot start twice after a clock correction", () =>
{
    // Once with a short jump of the clock, once after the permit's whole time really passed.
    foreach (var passed in new[] { 0, 1000 })
    {
        var verifier = Verifier(out var clock);
        Is(verifier.Verify(Signed(General())), Refusal.None);
        True(verifier.StartCall(call) is not null);
        clock.Pass(passed, start.AddSeconds(1000));
        Is(verifier.Verify(Signed(Later(2, 1000))), Refusal.None);
        True(verifier.StartCall(call with { Dispatch = Guid.NewGuid(), PermitDeadlineUnixMs = t0 + 1900 * Second }) is not null);
        clock.Jump(start.AddSeconds(10));
        Is(verifier.Verify(Signed(Later(3, 10))), Refusal.None);
        True(verifier.StartCall(call) is null);
        True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is not null);
    }
});
Check("a permit that was seen past its deadline stays refused after the clock is set back", () =>
{
    foreach (var proofIsCurrent in new[] { true, false })
    {
        var verifier = Verifier(out var clock);
        Is(verifier.Verify(Signed(General())), Refusal.None);
        clock.Jump(start.AddSeconds(900));
        if (proofIsCurrent) Is(verifier.Verify(Signed(Later(2, 900))), Refusal.None);
        True(verifier.StartCall(call) is null);
        clock.Jump(start.AddSeconds(10));
        Is(verifier.Verify(Signed(Later(3, 10))), Refusal.None);
        True(verifier.StartCall(call) is null);
        True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is not null);
    }
});
Check("a call that was refused for want of a current proof can start on the next one", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    clock.Pass(60, start.AddSeconds(60));
    True(verifier.StartCall(call) is null);
    Is(verifier.Verify(Signed(Later(2, 60))), Refusal.None);
    True(verifier.StartCall(call) is { Current: true });
});
Check("a call cannot start on a proof that is older than one seen expired", () =>
{
    var verifier = Verifier(out var clock);
    Is(verifier.Verify(Signed(General() with { Sequence = 5 })), Refusal.None);
    clock.Pass(2, start.AddSeconds(2));
    Is(verifier.Verify(Signed(General() with { Sequence = 6, ExpiresUnixMs = t0 + 1 * Second })), Refusal.Expired);
    Is(verifier.Verify(Signed(General() with { Sequence = 5 })), Refusal.Expired);
    True(verifier.StartCall(call) is null);
    Is(verifier.Verify(Signed(Later(7, 2))), Refusal.None);
    True(verifier.StartCall(call) is { Current: true });
});
Check("a proof first read after the owner's 30 days stays refused after the clock is set back", () =>
{
    var verifier = Verifier(out var clock);
    var old = General() with { Sequence = 3, OwnerConfirmedUnixMs = t0 - 30 * Day + 1 * Second };
    clock.Jump(start.AddSeconds(2));
    Is(verifier.Verify(Signed(old)), Refusal.OwnerConfirmation);
    clock.Jump(start.AddSeconds(1));
    Is(verifier.Verify(Signed(old)), Refusal.Expired);
    Is(verifier.Verify(Signed(General() with { Sequence = 4 })), Refusal.None);
});
Check("time that one reader noticed counts for the verifier and every running call", () =>
{
    var other = call with { Dispatch = Guid.NewGuid() };
    foreach (var look in new Action<SenderProofVerifier, SenderProofCall>[]
    {
        (_, first) => True(!first.Current),
        (_, first) => Is(first.Renew(Signed(ForCall(2, 60))), Refusal.Lapsed),
        (verifier, _) => Is(verifier.Verify(Signed(General())), Refusal.Expired),
        (verifier, _) => True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is null)
    })
    {
        var verifier = Verifier(out var clock);
        Is(verifier.Verify(Signed(General())), Refusal.None);
        var first = verifier.StartCall(call)!;
        var second = verifier.StartCall(other)!;
        clock.Jump(start.AddSeconds(60));
        look(verifier, first);
        clock.Jump(start.AddSeconds(1));
        True(!first.Current);
        True(!second.Current);
        True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is null);
        Is(verifier.Verify(Signed(General())), Refusal.Expired);
    }
});
Check("a permit seen past its deadline before the first proof stays refused after the clock is set back", () =>
{
    foreach (var refuse in new[] { false, true }) // The second time a proof was read but never accepted.
    {
        var verifier = Verifier(out var clock);
        clock.Jump(start.AddSeconds(900));
        if (refuse) Is(verifier.Verify(Signed(General())), Refusal.Expired);
        True(verifier.StartCall(call) is null);
        clock.Jump(start.AddSeconds(10));
        Is(verifier.Verify(Signed(Later(2, 10))), Refusal.None);
        True(verifier.StartCall(call) is null);
        True(verifier.StartCall(call with { Dispatch = Guid.NewGuid() }) is { Current: true });
    }
});
Check("a call that was refused before the first proof can start after it", () =>
{
    var verifier = Verifier(out var clock);
    clock.Pass(899, start.AddSeconds(899));
    True(verifier.StartCall(call) is null);
    Is(verifier.Verify(Signed(Later(1, 899))), Refusal.None);
    True(verifier.StartCall(call) is { Current: true });
});
Check("every entry point gives the right answer in every clock state", () =>
{
    // One proof and one call from second 0, then a clock state. Each entry point is the first to be asked after it.
    var states = new (string Name, long Shown, bool Alive, Refusal Renewal, Action<TestClock, SenderProofVerifier> Enter)[]
    {
        ("current", 10, true, Refusal.None, (clock, _) => clock.Pass(10, start.AddSeconds(10))),
        ("expired", 60, false, Refusal.Lapsed, (clock, _) => clock.Pass(60, start.AddSeconds(60))),
        ("sleep noticed, clock back", 1, true, Refusal.None, (clock, verifier) => Noticed(clock, verifier, 50, 1)),
        ("expiry noticed, clock back", 1, false, Refusal.Lapsed, (clock, verifier) => Noticed(clock, verifier, 60, 1)),
        ("clock ahead", 800, false, Refusal.Lapsed, (clock, _) => clock.Jump(start.AddSeconds(800))),
        ("clock a little back", -10, true, Refusal.None, (clock, _) => clock.Pass(20, start.AddSeconds(-10))),
        ("clock far back", -3600, true, Refusal.Expired, (clock, _) => clock.Pass(20, start.AddHours(-1)))
    };
    foreach (var state in states)
    {
        (SenderProofVerifier, SenderProofCall) Enter()
        {
            var verifier = Verifier(out var clock);
            Is(verifier.Verify(Signed(General())), Refusal.None);
            var running = verifier.StartCall(call)!;
            state.Enter(clock, verifier);
            return (verifier, running);
        }
        void Expect<T>(string entry, T actual, T expected)
        {
            if (!Equals(actual, expected))
                throw new InvalidOperationException($"{state.Name}, {entry}: expected {expected}, got {actual}");
        }
        var next = call with { Dispatch = Guid.NewGuid(), PermitDeadlineUnixMs = t0 + (state.Shown + 900) * Second };
        var (verifier, running) = Enter();
        Expect("Verify again", verifier.Verify(Signed(General())), state.Alive ? Refusal.None : Refusal.Expired);
        (verifier, _) = Enter();
        // Far back, the deadline has passed by the verifier's own time until a new proof brings the corrected clock.
        Expect("StartCall", verifier.StartCall(next) is not null, state.Alive && state.Shown > -900);
        (_, running) = Enter();
        Expect("Current", running.Current, state.Alive);
        (_, running) = Enter();
        Expect("Renew", running.Renew(Signed(ForCall(9, state.Shown))), state.Renewal);
        (verifier, running) = Enter();
        Expect("Verify new", verifier.Verify(Signed(Later(9, state.Shown))), Refusal.None);
        Expect("StartCall after a new proof", verifier.StartCall(next) is { Current: true }, true);
        Expect("Current after a new proof", running.Current, state.Alive);
    }
    void Noticed(TestClock clock, SenderProofVerifier verifier, long ahead, long back)
    {
        clock.Jump(start.AddSeconds(ahead));
        verifier.Verify([]);
        clock.Jump(start.AddSeconds(back));
    }
});
Check("mixed calls and clock changes never revive a proof, a permit or a call", () =>
{
    // Compares many repeatable random sequences with a simple model. Each holder of a proof has its own time: it runs
    // on with the counter and takes the shown clock whenever anything is asked.
    for (var seed = 0; seed < 3000; seed++)
    {
        var random = new Random(seed);
        var verifier = Verifier(out var clock);
        long shown = t0, known = 0, seenExpired = 0, sequence = 0;
        var issued = new List<Payload>();
        Payload? last = null;
        var permits = new List<Call>();
        var closed = new HashSet<Guid>(); // Started, or asked for past the deadline.
        var calls = new List<Running>();
        var log = new List<string>();

        void Expect<T>(string entry, T actual, T expected)
        {
            log.Add($"{entry} at {(shown - t0) / Second} s: {actual}");
            if (!Equals(actual, expected))
                throw new InvalidOperationException($"seed {seed}, expected {expected}: {string.Join("; ", log)}");
        }
        void Look()
        {
            if (last is not null) known = Math.Max(known, shown);
            foreach (var running in calls) running.Known = Math.Max(running.Known, shown);
        }
        Payload Issue(Call? forCall)
        {
            sequence++;
            var ends = shown + random.Next(1, 61) * Second;
            return new(1, Purpose, binding, t0 - Day, sequence, shown - sequence,
                Math.Min(ends - sequence, forCall?.PermitDeadlineUnixMs ?? long.MaxValue), forCall);
        }

        for (var step = 0; step < 14; step++)
        {
            if (random.Next(2) == 0)
            {
                var ran = random.Next(3) == 0 ? random.Next(1, 70) * Second : 0;
                shown = random.Next(3) == 0 ? shown + ran : t0 + new long[] { 0, 1, 10, 50, 60, 899, 900, 1000 }[random.Next(8)] * Second;
                clock.Pass(ran / Second, DateTimeOffset.FromUnixTimeMilliseconds(shown));
                known += ran;
                foreach (var running in calls) running.Known += ran;
            }
            switch (random.Next(5))
            {
                case 0 or 1: // Verify: a new proof, another one from the last check, or any earlier one.
                    var kind = random.Next(3);
                    if (kind == 0 || issued.Count == 0) issued.Add(Issue(null));
                    else if (kind == 1) issued.Add(issued[^1] with { Sequence = ++sequence });
                    if (random.Next(4) == 0) break; // Held back.
                    var proof = kind == 2 ? issued[random.Next(issued.Count)] : issued[^1];
                    Look();
                    var time = proof.ObservedUnixMs == last?.ObservedUnixMs ? known : shown;
                    Refusal expected;
                    if (time < proof.ObservedUnixMs) expected = Refusal.NotYetValid;
                    else if (time >= proof.ExpiresUnixMs)
                    {
                        expected = Refusal.Expired;
                        seenExpired = Math.Max(seenExpired, proof.Sequence);
                    }
                    else if (proof.Sequence < last?.Sequence) expected = Refusal.Sequence;
                    else if (proof.Sequence <= seenExpired) expected = Refusal.Expired;
                    else
                    {
                        expected = Refusal.None;
                        (last, known) = (proof, time);
                    }
                    Expect($"Verify {proof.Sequence}", verifier.Verify(Signed(proof)), expected);
                    break;
                case 2: // StartCall: a new permit or any earlier one.
                    if (permits.Count == 0 || random.Next(2) == 0)
                        permits.Add(call with { Dispatch = new Guid(seed + 1, 0, 0, new byte[7].Append((byte)permits.Count).ToArray()),
                            PermitDeadlineUnixMs = shown + random.Next(1, 902) * Second });
                    var permit = permits[random.Next(permits.Count)];
                    Look();
                    var asked = last is null ? shown : known;
                    var late = asked >= permit.PermitDeadlineUnixMs;
                    var starts = !late && !closed.Contains(permit.Dispatch) && last is not null && last.Sequence > seenExpired &&
                        asked >= last.ObservedUnixMs && asked < last.ExpiresUnixMs && permit.PermitDeadlineUnixMs - asked <= 900 * Second;
                    if (late || starts) closed.Add(permit.Dispatch);
                    var started = verifier.StartCall(permit);
                    Expect($"StartCall {permits.IndexOf(permit)}", started is not null, starts);
                    if (started is not null) calls.Add(new(started, last!) { Known = known });
                    break;
                case 3 when calls.Count > 0:
                    var current = calls[random.Next(calls.Count)];
                    Look();
                    Expect($"Current {calls.IndexOf(current)}", current.Call.Current, current.Alive);
                    break;
                case 4 when calls.Count > 0:
                    var renewed = calls[random.Next(calls.Count)];
                    if (shown >= renewed.Call.Call.PermitDeadlineUnixMs) break; // The guard signs nothing then.
                    var renewal = Issue(renewed.Call.Call);
                    if (renewal.ExpiresUnixMs <= renewal.ObservedUnixMs) break;
                    Look();
                    var answer = !renewed.Alive ? Refusal.Lapsed : renewed.Known >= renewal.ExpiresUnixMs ? Refusal.Expired : Refusal.None;
                    Expect($"Renew {calls.IndexOf(renewed)}", renewed.Call.Renew(Signed(renewal)), answer);
                    if (answer == Refusal.None) renewed.Last = renewal;
                    break;
            }
        }
    }
});
Check("changing the caller's key bytes does not change the pinned key", () =>
{
    var spki = key.ExportSubjectPublicKeyInfo();
    var verifier = new SenderProofVerifier(new(spki, Digest(spki), binding), new TestClock(start));
    otherKey.ExportSubjectPublicKeyInfo().CopyTo(spki, 0);
    Is(verifier.Verify(Sign(General(), otherKey)), Refusal.Signature);
    Is(verifier.Verify(Signed(General())), Refusal.None);
});
Check("a direct check with an unpinned key is refused", () =>
{
    var other = otherKey.ExportSubjectPublicKeyInfo();
    Is(Open(Sign(General(), otherKey), new(other, Hex('0'), binding), out var opened), Refusal.Disabled);
    True(opened is null);
});
Check("a trust configuration with missing or invalid values is refused", () =>
{
    var spki = key.ExportSubjectPublicKeyInfo();
    var explicitCurve = Convert.FromBase64String(ExplicitP256);
    SenderProofTrust[] bad =
    [
        new(null!, Digest(spki), binding), new([], Digest([]), binding), new(spki, Digest(spki), null!),
        new(spki, Digest(spki), binding with { Model = "" }), new(explicitCurve, Digest(explicitCurve), binding)
    ];
    foreach (var trust in bad)
        Throws<InvalidDataException>(() => new SenderProofVerifier(trust, new TestClock(start)));
    Throws<ArgumentNullException>(() => new SenderProofVerifier(null, null!));
    Throws<ArgumentNullException>(() => Sign(General(), null!));
});
Check("every value outside its documented limits is refused", () =>
{
    const long Late = 253_402_300_800_000;
    var renewed = ForCall(1, 0);
    Payload[] bad =
    [
        .. new[]
        {
            binding with { Profile = "" }, binding with { Profile = new string('p', 33) },
            binding with { RouteSha256 = "x" }, binding with { AccountSha256 = "x" }, binding with { GuardSha256 = "x" },
            binding with { SenderSha256 = "x" }, binding with { TlsHelperSha256 = "x" }, binding with { NetworkLimitSha256 = "x" },
            binding with { Model = new string('m', 129) },
            binding with { Destination = "https://provider.example.invalid/" + new string('d', 224) },
            binding with { Destination = "https://Provider.example.invalid/v1" },
            binding with { Destination = "https://provider.example.invalid:443/v1" },
            binding with { Destination = "https://provider.example.invalid" },
            binding with { Destination = "https://provider.example.invalid/a/../v1" },
            binding with { Destination = "https://provider.example.invalid/%zz" }
        }.Select(value => General() with { Binding = value }),
        General() with { OwnerConfirmedUnixMs = 0 }, General() with { OwnerConfirmedUnixMs = long.MinValue },
        General() with { OwnerConfirmedUnixMs = Late }, General() with { ExpiresUnixMs = 0 },
        General() with { ExpiresUnixMs = Late }, General() with { ObservedUnixMs = Late },
        renewed with { Call = call with { Dispatch = Guid.Empty } }, renewed with { Call = call with { PermitSha256 = "x" } },
        renewed with { Call = call with { PermitDeadlineUnixMs = 0 } }, renewed with { Call = call with { PermitDeadlineUnixMs = Late } }
    ];
    foreach (var payload in bad)
        Is(Verifier(out _).Verify(Forged(payload)), Refusal.Malformed);
});
Check("missing and null objects are refused without a crash", () =>
{
    var good = Encoding.UTF8.GetString(Encode(General()));
    var from = good.IndexOf("\"binding\":", StringComparison.Ordinal);
    var to = good.IndexOf("\"ownerConfirmedUnixMs\"", StringComparison.Ordinal);
    foreach (var replacement in new[] { "", "\"binding\":null," })
        Is(Verifier(out _).Verify(Seal(Encoding.UTF8.GetBytes(good[..from] + replacement + good[to..]))), Refusal.Malformed);
});
Check("an empty or oversized payload is refused before its signature", () =>
{
    foreach (var size in new[] { 0, 2049 })
        Is(Verifier(out _).Verify(JsonSerializer.SerializeToUtf8Bytes(new
            { version = 1, algorithm = "ES256", payload = new byte[size], signature = new byte[64] })), Refusal.Malformed);
});
Check("a refused renewal leaves the last good proof in force", () =>
{
    var active = Started(out var clock);
    clock.Set(start.AddSeconds(30));
    Is(active.Renew(Sign(ForCall(2, 30), otherKey)), Refusal.Signature);
    True(active.Current);
    clock.Set(start.AddSeconds(60));
    True(!active.Current);
});
Check("a renewal for another dispatch, permit or deadline is refused", () =>
{
    var active = Started(out _);
    Is(active.Renew(Signed(General() with { Sequence = 2 })), Refusal.Call);
    Is(active.Renew(Signed(ForCall(2, 0) with { Call = call with { Dispatch = Guid.NewGuid() } })), Refusal.Call);
    Is(active.Renew(Signed(ForCall(2, 0) with { Call = call with { PermitSha256 = Hex('2') } })), Refusal.Call);
    Is(active.Renew(Signed(ForCall(2, 0) with { Call = call with { PermitDeadlineUnixMs = t0 + 800 * Second } })), Refusal.Call);
    Is(active.Renew(Signed(ForCall(2, 0) with { Binding = binding with { RouteSha256 = Hex('0') } })), Refusal.Binding);
});
Check("a call proof may not outlive its permit", () =>
{
    var active = Started(out _);
    Is(active.Renew(Forged(ForCall(2, 0) with { Call = call with { PermitDeadlineUnixMs = t0 + 59 * Second } })), Refusal.Duration);
});
Check("renewals of one call keep their own order", () =>
{
    var verifier = Verifier(out _);
    Is(verifier.Verify(Signed(General() with { Sequence = 5 })), Refusal.None);
    var first = verifier.StartCall(call)!;
    var second = verifier.StartCall(call with { Dispatch = Guid.Parse("11111111-2222-4333-8444-555555555555") })!;
    Is(second.Renew(Signed(ForCall(9, 0) with { Call = second.Call })), Refusal.None);
    Is(verifier.Verify(Signed(General() with { Sequence = 10 })), Refusal.None);
    Is(first.Renew(Signed(ForCall(4, 0))), Refusal.Sequence);
    Is(first.Renew(Signed(ForCall(5, 0))), Refusal.Sequence);
    var renewed = Signed(ForCall(8, 0));
    Is(first.Renew(renewed), Refusal.None);
    Is(first.Renew(renewed), Refusal.None);
    Is(first.Renew(Signed(ForCall(7, 0))), Refusal.Sequence);
});
Check("the recorded example keeps its exact bytes and verifies", () =>
{
    var example = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "example-v1.json")))!;
    var spki = Convert.FromBase64String(example["publicKey"]!.GetValue<string>());
    var payload = ForCall(7, 30);
    True(Encoding.UTF8.GetString(Encode(payload)) == example["payload"]!.GetValue<string>());
    var clock = new TestClock(start);
    var verifier = new SenderProofVerifier(new(spki, Digest(spki), binding), clock);
    Is(verifier.Verify(Bytes(example["generalEnvelope"]!)), Refusal.None);
    var active = verifier.StartCall(call)!;
    clock.Set(start.AddSeconds(30));
    Is(active.Renew(Bytes(example["callEnvelope"]!)), Refusal.None);
});

Console.WriteLine($"Sender proof checks: {passed} passed, {failures} failed, 0 skipped.");
return failures == 0 ? 0 : 1;

Payload General() => new(1, Purpose, binding, t0 - Day, 1, t0, t0 + 60 * Second, null);
Payload Later(long sequence, long second) => General() with { Sequence = sequence, ObservedUnixMs = t0 + second * Second,
    ExpiresUnixMs = t0 + (second + 60) * Second };
Payload ForCall(long sequence, long second) => new(1, Purpose, binding, t0 - Day, sequence, t0 + second * Second,
    Math.Min(t0 + (second + 60) * Second, call.PermitDeadlineUnixMs), call);
byte[] Signed(Payload payload) => Sign(payload, key);
// A guard that ignores its own rules: valid signature over values that Sign refuses.
byte[] Forged(Payload payload) => Seal(Encode(payload));
byte[] Seal(byte[] payload) => JsonSerializer.SerializeToUtf8Bytes(new
{
    version = 1, algorithm = "ES256", payload,
    signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
});
SenderProofTrust Trust(Binding expected)
{
    var spki = key.ExportSubjectPublicKeyInfo();
    return new(spki, Digest(spki), expected);
}
SenderProofVerifier Verifier(out TestClock clock) => new(Trust(binding), clock = new TestClock(start));
SenderProofCall Started(out TestClock clock)
{
    var verifier = Verifier(out clock);
    Is(verifier.Verify(Signed(General())), Refusal.None);
    return verifier.StartCall(call)!;
}
static string Hex(char digit) => new(digit, 64);
static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());

void Check(string name, Action body)
{
    try
    {
        body();
        passed++;
        Console.WriteLine("PASS " + name);
    }
    catch (Exception failure)
    {
        failures++;
        Console.WriteLine($"FAIL {name}: {failure.GetType().Name}: {failure.Message}");
    }
}
static void Is(Refusal actual, Refusal expected)
{
    if (actual != expected) throw new InvalidOperationException($"expected {expected}, got {actual}");
}
static void True(bool value)
{
    if (!value) throw new InvalidOperationException("condition is false");
}
static void Throws<T>(Action body) where T : Exception
{
    try { body(); }
    catch (T) { return; }
    throw new InvalidOperationException($"expected {typeof(T).Name}");
}

sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset current = now;
    private TimeSpan real;
    // Real time passes. Going back to an earlier value moves only the displayed clock.
    public void Set(DateTimeOffset value)
    {
        if (value > current) real += value - current;
        current = value;
    }
    // Real time passes while the displayed clock shows something else.
    public void Pass(double seconds, DateTimeOffset shown) => (real, current) = (real + TimeSpan.FromSeconds(seconds), shown);
    // The displayed clock jumps and the running-time counter stands still, as during Mac sleep.
    public void Jump(DateTimeOffset shown) => current = shown;
    public override DateTimeOffset GetUtcNow() => current;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => real.Ticks;
}
sealed class Running(SenderProofCall call, Payload launch)
{
    internal SenderProofCall Call => call;
    internal Payload Last = launch;
    internal long Known;
    internal bool Alive => Known < Last.ExpiresUnixMs && Known < Call.Call.PermitDeadlineUnixMs;
}
