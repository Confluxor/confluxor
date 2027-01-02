using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.CredentialGuard;
using Confluxor.Worker.Inference;
using static SignInChecks;

/// <summary>Offline checks of the signed proof. The product's own verifier judges every proof. Nothing real is used.</summary>
internal static class ProofChecks
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly Guid Deployment = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly string Hash = new('A', 64);

    internal static async Task<int> Run(string folder)
    {
        Fixture = Path.GetFullPath(folder);
        using var openAi = new Provider();
        async Task With(Func<World, Task> body, int left = 7200)
        {
            openAi.Reset();
            using var world = new World(openAi, left);
            await body(world);
        }

        // The key and the counter
        await SignInChecks.Check("the first start makes a private key, its public key and a counter, and later starts keep them", () =>
        {
            var home = SignInChecks.Folder();
            byte[] first;
            using (var key = new GuardProofKey(home))
            {
                first = key.PublicKey;
                SignInChecks.Require(key.Next() == 1 && key.Next() == 2, "count");
            }
            foreach (var name in new[] { GuardProofKey.KeyName, GuardProofKey.PublicName, GuardProofKey.SequenceName })
                SignInChecks.Require(File.GetUnixFileMode(Path.Combine(home, name)) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "mode of " + name);
            using var again = new GuardProofKey(home);
            SignInChecks.Require(first.Length > 0 && again.PublicKey.SequenceEqual(first) && again.Next() == 3, "restart");
            SignInChecks.Require(File.ReadAllBytes(Path.Combine(home, GuardProofKey.PublicName)).SequenceEqual(first), "public file");
            SignInChecks.Require(SenderProof.ValidTrust(new(first, Convert.ToHexString(SHA256.HashData(first)), Example)), "not usable by the verifier");
        });
        await SignInChecks.Check("a number is on the disk before it is given out", () =>
        {
            var home = SignInChecks.Folder();
            using var key = new GuardProofKey(home);
            for (var i = 1; i < 4; i++) SignInChecks.Require(key.Next() == i && File.ReadAllText(Path.Combine(home, GuardProofKey.SequenceName)) == i.ToString(), "saved late");
            File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try { SignInChecks.Throws<IOException>(() => key.Next()); }
            finally { File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
            SignInChecks.Require(key.Next() == 4 && key.Next() == 5, "after a failed write");
        });
        foreach (var (reason, damage) in new (string, Action<string>)[]
        {
            ("the counter is missing", home => File.Delete(Path.Combine(home, GuardProofKey.SequenceName))),
            ("the counter is not a number", home => File.WriteAllText(Path.Combine(home, GuardProofKey.SequenceName), "1x")),
            ("the counter is negative", home => File.WriteAllText(Path.Combine(home, GuardProofKey.SequenceName), "-1")),
            ("the counter is empty", home => File.WriteAllText(Path.Combine(home, GuardProofKey.SequenceName), "")),
            ("the counter is used up", home => File.WriteAllText(Path.Combine(home, GuardProofKey.SequenceName), "9007199254740992")),
            ("the counter is far too long", home => File.WriteAllText(Path.Combine(home, GuardProofKey.SequenceName), new string('0', 1100) + "1")),
            ("there is something after the key", home => File.AppendAllText(Path.Combine(home, GuardProofKey.KeyName), "x")),
            ("the key is a link", home => Link(home, GuardProofKey.KeyName)),
            ("the public key is a link", home => Link(home, GuardProofKey.PublicName)),
            ("the counter is a link", home => Link(home, GuardProofKey.SequenceName)),
            ("another account may read the public key", home => File.SetUnixFileMode(Path.Combine(home, GuardProofKey.PublicName), (UnixFileMode)0b110_100_000)),
            ("another account may write the counter", home => File.SetUnixFileMode(Path.Combine(home, GuardProofKey.SequenceName), (UnixFileMode)0b110_000_010)),
            ("the public key is missing", home => File.Delete(Path.Combine(home, GuardProofKey.PublicName))),
            ("the public key belongs to another key", home => { using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256); File.WriteAllBytes(Path.Combine(home, GuardProofKey.PublicName), other.ExportSubjectPublicKeyInfo()); }),
            ("the key is damaged", home => File.WriteAllText(Path.Combine(home, GuardProofKey.KeyName), "x")),
            ("the key is another kind", home => { using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384); File.WriteAllBytes(Path.Combine(home, GuardProofKey.KeyName), other.ExportPkcs8PrivateKey()); File.WriteAllBytes(Path.Combine(home, GuardProofKey.PublicName), other.ExportSubjectPublicKeyInfo()); }),
            ("another account may read the key", home => File.SetUnixFileMode(Path.Combine(home, GuardProofKey.KeyName), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead)),
            ("another account may read the folder", home => File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead))
        })
            await SignInChecks.Check("the guard does not start when " + reason, () =>
            {
                var home = SignInChecks.Folder();
                using (var key = new GuardProofKey(home)) key.Next();
                damage(home);
                Refuses(() => new GuardProofKey(home).Dispose());
            });
        await SignInChecks.Check("the key's folder is not taken through a link", () =>
        {
            var home = SignInChecks.Folder();
            using (var key = new GuardProofKey(home)) key.Next();
            var link = home + "-link";
            Directory.CreateSymbolicLink(link, home);
            Refuses(() => new GuardProofKey(link).Dispose());
        });
        if (OperatingSystem.IsMacOS())
            foreach (var name in new[] { "", GuardProofKey.KeyName, GuardProofKey.PublicName, GuardProofKey.SequenceName })
                await SignInChecks.Check($"an extra macOS access rule on {(name == "" ? "the key's folder" : name)} is refused", () =>
                {
                    var home = SignInChecks.Folder();
                    using (var key = new GuardProofKey(home)) key.Next();
                    using var chmod = System.Diagnostics.Process.Start("/bin/chmod", ["+a", "everyone allow read", Path.Combine(home, name)]);
                    chmod.WaitForExit();
                    SignInChecks.Require(chmod.ExitCode == 0, "fixture");
                    Refuses(() => new GuardProofKey(home).Dispose());
                });
        await SignInChecks.Check("the last possible number is given out once, and then none", () =>
        {
            var home = SignInChecks.Folder();
            using (var key = new GuardProofKey(home)) key.Next();
            var file = Path.Combine(home, GuardProofKey.SequenceName);
            File.WriteAllText(file, "9007199254740990");
            using var last = new GuardProofKey(home);
            SignInChecks.Require(last.Next() == 9_007_199_254_740_991, "the last one");
            Refuses(() => last.Next());
            SignInChecks.Require(File.ReadAllText(file) == "9007199254740991", "the file went on");
        });
        await SignInChecks.Check("two guards cannot use the same key", () =>
        {
            var home = SignInChecks.Folder();
            using var first = new GuardProofKey(home);
            SignInChecks.Throws<IOException>(() => new GuardProofKey(home).Dispose());
        });

        // The installed files
        await SignInChecks.Check("a folder's hash covers each file's contents and path, in the documented form", () =>
        {
            var home = Program("a");
            Directory.CreateDirectory(Path.Combine(home, "b"));
            File.WriteAllText(Path.Combine(home, "b", "é"), "2");
            File.WriteAllText(Path.Combine(home, "b.x"), "3");
            File.WriteAllText(Path.Combine(home, "Z"), "4");
            var text = string.Concat(new[] { ("Z", "4"), ("a", "a"), ("b.x", "3"), ("b/é", "2") }.Select(file => $"{Of(file.Item2)}  {file.Item1}\n"));
            SignInChecks.Require(GuardInstalledFiles.Folder(home) == Of(text), "manifest");
            SignInChecks.Require(GuardInstalledFiles.File(Path.Combine(home, "a")) == Of("a"), "file");
        });
        foreach (var (reason, change) in new (string, Action<string>)[]
        {
            ("a link to a file", home => File.CreateSymbolicLink(Path.Combine(home, "link"), Path.Combine(home, "a"))),
            ("a link to a folder", home => Directory.CreateSymbolicLink(Path.Combine(home, "link"), SignInChecks.Folder())),
            ("a file that others may change", home => File.SetUnixFileMode(Path.Combine(home, "a"), (UnixFileMode)0b110_110_100)),
            ("a folder that others may change", home => File.SetUnixFileMode(Directory.CreateDirectory(Path.Combine(home, "open")).FullName, (UnixFileMode)0b111_111_101)),
            ("a line break in a name", home => File.WriteAllText(Path.Combine(home, "x\ny"), "")),
            ("no files", home => File.Delete(Path.Combine(home, "a")))
        })
            await SignInChecks.Check("a program folder is refused with " + reason, () =>
            {
                var home = Program("a");
                change(home);
                SignInChecks.Throws<IOException>(() => GuardInstalledFiles.Folder(home));
            });

        // Root owns this folder and everyone may add files to it. The shared storage check accepts that.
        var shared = OperatingSystem.IsMacOS() ? "/private/var/tmp" : "/var/tmp";
        await SignInChecks.Check("a program folder that everyone may add to is refused, also when root owns it", () =>
            Open(() => GuardInstalledFiles.Folder(shared)));
        await SignInChecks.Check("a file in a folder that everyone may add to is refused, also when root owns the folder", () =>
        {
            var file = Path.Combine(shared, "cg-" + Guid.NewGuid());
            File.WriteAllText(file, "x");
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            try
            {
                Open(() => GuardInstalledFiles.File(file));
                Open(() => GuardConfiguration.Load(file));
            }
            finally { File.Delete(file); }
        });

        // Settings
        foreach (var (reason, change) in new (string, Func<GuardProofSettings, GuardProofSettings>)[]
        {
            ("another host", settings => settings with { Destination = "https://example.com/v1/responses" }),
            ("another port", settings => settings with { Destination = "https://api.openai.com:8443/v1/responses" }),
            ("no TLS", settings => settings with { Destination = "http://api.openai.com/v1/responses" }),
            ("an address in another form", settings => settings with { Destination = "https://API.openai.com/v1/responses" }),
            ("no installation", settings => settings with { Deployment = Guid.Empty }),
            ("a route hash in small letters", settings => settings with { RouteSha256 = Hash.ToLowerInvariant() }),
            ("a wrong model name", settings => settings with { Model = "model 1" }),
            ("a wrong profile name", settings => settings with { Profile = "A" }),
            ("no provider", settings => settings with { Provider = "" }),
            ("a space in the provider", settings => settings with { Provider = "chatgpt direct" }),
            ("a link instead of the TLS helper", settings => settings with { TlsHelperFile = LinkTo(settings.TlsHelperFile) }),
            ("a link instead of the network limit", settings => settings with { NetworkLimitFile = LinkTo(settings.NetworkLimitFile) }),
            ("a missing sender", settings => settings with { SenderDirectory = settings.SenderDirectory + "x" }),
            ("a missing network limit", settings => settings with { NetworkLimitFile = settings.NetworkLimitFile + "x" }),
            ("a missing TLS helper", settings => settings with { TlsHelperFile = settings.TlsHelperFile + "x" })
        })
            await SignInChecks.Check("the guard signs nothing with " + reason, () => With(world =>
            {
                Refuses(() => world.Make(change(world.Settings)));
                return Task.CompletedTask;
            }));

        await SignInChecks.Check("the binding is the one that the sender's own route calculated for the same made-up installation", () => With(async world =>
        {
            // The sender's PersonalSenderRoute.Trust returned these values. The guard measures the four files itself.
            world.Proof = world.Make(world.Settings with { Deployment = Guid.Parse("0f8b5c1e-6f0a-4c53-9d2e-3b7a1c9e4d20"),
                RouteSha256 = "BA1BB5E35590484CFC5BA2C9A2E525D147E1F8D37F6AA72E2C27891D40CD605D" });
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(JsonNode.Parse((await world.Renew())!)!["payload"]!.GetValue<string>()));
            SignInChecks.Require(text.Contains(
                "\"binding\":{\"deployment\":\"0f8b5c1e-6f0a-4c53-9d2e-3b7a1c9e4d20\",\"profile\":null," +
                "\"routeSha256\":\"BA1BB5E35590484CFC5BA2C9A2E525D147E1F8D37F6AA72E2C27891D40CD605D\"," +
                "\"accountSha256\":\"932779771FA6B0E7CEBF470A7DFFA212EF00635A1C497D1ED98F96E4967178E9\"," +
                "\"model\":\"model-1\",\"destination\":\"https://api.openai.com/v1/responses\"," +
                "\"guardSha256\":\"C7A6ED9B118B472AB97C24BB790B623513982AF8D4A89F515D64157C3E8FC218\"," +
                "\"senderSha256\":\"F91B55379402F8B8E65D4153406011D348CA9766DA28C0F0AA7D4FFCB7D7E0D8\"," +
                "\"tlsHelperSha256\":\"E81D3B0E9D82FEAAF5F6E55BDFF24731D7EEE08632FFA63801E6397290C5D20A\"," +
                "\"networkLimitSha256\":\"55EA09E5715D0A8D9D94018D473BF23B2D7E630C2ADB1F1ACAD3BADA74C6FD05\"}"), text);
        }));

        // General proofs
        await SignInChecks.Check("a general proof is accepted and holds exactly the measured facts", () => With(async world =>
        {
            var before = world.Clock.GetUtcNow().ToUnixTimeMilliseconds();
            var proof = await world.Renew();
            SignInChecks.Require(world.Verifier().Verify(proof!) == SenderProof.Refusal.None, "refused");
            var read = Payload(proof!);
            SignInChecks.Require(read.Binding == world.Binding && read.Sequence == 1 && read.Call is null, "facts");
            SignInChecks.Require(read.ObservedUnixMs >= before && read.ExpiresUnixMs == read.ObservedUnixMs + 60_000, "times");
            SignInChecks.Require(read.OwnerConfirmedUnixMs == world.Confirmed!.Value.ToUnixTimeMilliseconds(), "confirmation");
        }));
        await SignInChecks.Check("only the confirmation that is kept with this sign-in makes a proof", () => With(async world =>
        {
            world.Proof = world.Make(world.Settings, world.Kept.Confirmed);
            SignInChecks.Require(await world.Renew() is null, "without a confirmation");
            var at = world.Clock.GetUtcNow().AddDays(-2);
            SignInChecks.Require(world.Kept.Confirm(world.Kept.View().Change, at), "not kept");
            SignInChecks.Require(Payload((await world.Renew())!).OwnerConfirmedUnixMs == at.ToUnixTimeMilliseconds(), "another time");
            world.Kept.Keep(Session());
            SignInChecks.Require(await world.Renew() is null, "used for another sign-in");
        }));
        await SignInChecks.Check("the reply holds the proof and nothing else", () => With(async world =>
        {
            var reply = await world.Ask(null);
            SignInChecks.Require(reply.Details?.EnumerateObject().Select(field => field.Name).SequenceEqual(["proof"]) == true, "fields");
        }));
        await SignInChecks.Check("the account in the proof is the binding that the sender uses today", () => With(async world =>
        {
            var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                """["chatgpt-direct","model-1","urn:uuid:11111111-2222-4333-8444-555555555555","client-1","account-1"]""")));
            SignInChecks.Require(Payload((await world.Renew())!).Binding.AccountSha256 == expected, "binding");
        }));
        // Values that the Worker's own SenderSubscriptionActivation.Binding returned for these two sign-ins.
        foreach (var (subject, expected) in new[]
        {
            ("account-1", "932779771FA6B0E7CEBF470A7DFFA212EF00635A1C497D1ED98F96E4967178E9"),
            ("auth0|a+b<é", "8D7FAA8B2BC4F857D7040800989D91E5B6E7491B133CE7F3F0D9D8BB20E85EE1")
        })
            await SignInChecks.Check($"the binding of {subject} has the value that the Worker calculated", () =>
            {
                using var kept = Kept(Session() with { Subject = subject }, openAi, out _);
                SignInChecks.Require(kept.AccountBinding(kept.View().Change, "chatgpt-direct", "model-1") == expected, "another value");
            });
        foreach (var (reason, details) in new (string, string)[]
        {
            ("empty details", "{}"), ("an empty dispatch", """{"dispatch":"00000000-0000-0000-0000-000000000000"}"""), ("a null dispatch", """{"dispatch":null}"""),
            ("facts to sign", """{"dispatch":"0f8fad5b-d9cb-469f-a165-70867728950e","model":"other"}"""), ("another kind of value", """{"dispatch":1}""")
        })
            await SignInChecks.Check($"a request with {reason} is refused, and ChatGPT is not asked", () => With(async world =>
            {
                SignInChecks.Require((await world.Ask(JsonDocument.Parse(details).RootElement)).Refusal == GuardRefusal.InvalidRequest && openAi.Attempts == 0, "accepted");
            }));
        await SignInChecks.Check("requests share one ChatGPT check, and a later proof is shorter", () => With(async world =>
        {
            var verifier = world.Verifier();
            var first = Payload(Good(verifier, await world.Renew()));
            world.Clock.Move(10 * Second);
            var second = Payload(Good(verifier, await world.Renew()));
            SignInChecks.Require(second.Sequence == 2 && second.ObservedUnixMs == first.ObservedUnixMs && second.ExpiresUnixMs == first.ExpiresUnixMs && openAi.Attempts == 1, "not shared");
            world.Clock.Move(6 * Second);
            SignInChecks.Require(Payload(Good(verifier, await world.Renew())).ObservedUnixMs > first.ObservedUnixMs && openAi.Attempts == 2, "not asked again");
        }));
        await SignInChecks.Check("many requests at once get proofs that are accepted in the order of their numbers", () => With(async world =>
        {
            var proofs = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(world.Renew)));
            var verifier = world.Verifier();
            foreach (var proof in proofs.OrderBy(proof => Payload(proof!).Sequence)) Good(verifier, proof);
            SignInChecks.Require(proofs.Select(proof => Payload(proof!).Sequence).Distinct().Count() == 12, "a number was used twice");
        }));
        await SignInChecks.Check("a request asks ChatGPT only when it is its turn, so a higher number never has an older check", () => With(async world =>
        {
            var hold = new TaskCompletionSource();
            var held = new TaskCompletionSource();
            var once = 0;
            world.BeforeConfirmed = () => { if (Interlocked.Increment(ref once) == 1) { held.SetResult(); hold.Task.Wait(); } };
            var slow = Task.Run(world.Renew);
            await held.Task;
            world.Clock.Move(16 * Second);
            var fast = Task.Run(world.Renew);
            await Task.Delay(500);
            var (entered, asked) = (Volatile.Read(ref once), openAi.Attempts);
            hold.SetResult();
            var (first, second) = (Payload((await slow)!), Payload((await fast)!));
            SignInChecks.Require(entered == 1 && asked == 1, "two at once");
            SignInChecks.Require(first.Sequence == 1 && second.Sequence == 2 && second.ObservedUnixMs > first.ObservedUnixMs && openAi.Attempts == 2, "order");
            world.Clock.Move(45 * Second); // The first check is over by now. The later one still allows a call.
            SignInChecks.Require((await world.Connect(await world.Announce())).Refusal is null, "the older check replaced the later one");
        }));
        await SignInChecks.Check("the files are measured once for each check, not for each request", () => With(async world =>
        {
            SignInChecks.Require(await world.Renew() is not null, "first");
            File.Delete(world.Settings.NetworkLimitFile);
            SignInChecks.Require(await world.Renew() is not null, "measured for a request");
            world.Clock.Move(16 * Second);
            SignInChecks.Require(await world.Renew() is null, "not measured for the new check");
        }));
        foreach (var (reason, prepare) in new (string, Action<World>)[]
        {
            ("the owner never confirmed", world => world.Confirmed = null),
            ("the confirmation is in the future", world => world.Confirmed = world.Clock.GetUtcNow().AddMinutes(1)),
            ("the confirmation has an impossible time", world => world.Confirmed = DateTimeOffset.MaxValue),
            ("the clock is set back after the check", world => world.BeforeConfirmed = () => world.Clock.Move(-5 * Second)),
            ("the clock is set back and the confirmation ended before the check", world =>
            {
                world.Confirmed = world.Clock.GetUtcNow().AddDays(-30).AddSeconds(-1);
                world.BeforeConfirmed = () => world.Clock.Move(-5 * Second);
            }),
            ("the confirmation is older than 30 days", world => world.Confirmed = world.Clock.GetUtcNow().AddDays(-30).AddSeconds(-1)),
            ("ChatGPT no longer offers the model", _ => openAi.Models = """{"models":[]}"""),
            ("ChatGPT does not answer", _ => openAi.Refuse = true),
            ("the sender's folder is gone", world => Directory.Move(world.Settings.SenderDirectory, world.Settings.SenderDirectory + "-moved")),
            ("others may change the network limit", world => File.SetUnixFileMode(world.Settings.NetworkLimitFile, (UnixFileMode)0b110_110_110))
        })
            await SignInChecks.Check($"no proof is signed when {reason}, and no number is used", () => With(async world =>
            {
                prepare(world);
                SignInChecks.Require(await world.Renew() is null, "signed");
                SignInChecks.Require(File.ReadAllText(Path.Combine(world.KeyHome, GuardProofKey.SequenceName)) == "0", "a number was used");
            }));
        await SignInChecks.Check("no proof is signed once the token is over and cannot be renewed, also from a recent check", () => With(async world =>
        {
            openAi.Route = seen => { openAi.Status = seen.Line.StartsWith("POST ") ? 429 : 200; return null; };
            SignInChecks.Require(await world.Renew() is not null, "while the token lasts");
            world.Clock.Move(6 * Second);
            SignInChecks.Require(await world.Renew() is null, "signed with a token that is over");
            SignInChecks.Require(File.ReadAllText(Path.Combine(world.KeyHome, GuardProofKey.SequenceName)) == "1", "a number was used");
        }, left: 5));
        await SignInChecks.Check("the owner's confirmation is read for the checked sign-in", () => With(async world =>
        {
            var asked = new List<int>();
            world.Proof = world.Make(world.Settings, number => { asked.Add(number); return world.Confirmed; });
            SignInChecks.Require(await world.Renew() is not null && asked is [var only] && only == world.Kept.View().Change && only != 0, "another sign-in");
        }));
        await SignInChecks.Check("a proof ends when the owner's confirmation becomes 30 days old", () => With(async world =>
        {
            world.Confirmed = world.Clock.GetUtcNow().AddDays(-30).AddSeconds(20);
            var read = Payload(Good(world.Verifier(), await world.Renew()));
            SignInChecks.Require(read.ExpiresUnixMs == world.Confirmed.Value.AddDays(30).ToUnixTimeMilliseconds(), "longer");
        }));
        foreach (var (file, change) in new (string, Action<World>)[]
        {
            ("the guard", world => File.AppendAllText(Path.Combine(world.GuardHome, "a"), "x")),
            ("the sender", world => File.WriteAllText(Path.Combine(world.Settings.SenderDirectory, "new"), "x")),
            ("the TLS helper", world => File.AppendAllText(world.Settings.TlsHelperFile, "x")),
            ("the network limit", world => File.AppendAllText(world.Settings.NetworkLimitFile, "x"))
        })
            await SignInChecks.Check($"a change of {file} is measured again, and the verifier refuses the new proof", () => With(async world =>
            {
                var verifier = world.Verifier();
                Good(verifier, await world.Renew());
                change(world);
                world.Clock.Move(16 * Second);
                SignInChecks.Require(verifier.Verify((await world.Renew())!) == SenderProof.Refusal.Binding, "accepted");
            }));
        await SignInChecks.Check("a sign-out during the check wins", () => With(async world =>
        {
            openAi.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var asking = world.Renew();
            await Until(() => openAi.Requests.Count == 1, "no request");
            await SignOut(world.Kept);
            openAi.Hold.SetResult();
            SignInChecks.Require(await asking is null, "signed");
        }));
        await SignInChecks.Check("a sign-out while the proof is made wins, and it allows no call", () => With(async world =>
        {
            world.BeforeConfirmed = () => SignOut(world.Kept).Wait();
            SignInChecks.Require(await world.Renew() is null, "signed");
            var permit = await world.Announce();
            SignInChecks.Require((await world.Connect(permit)).Refusal is not null && world.Dials == 0, "opened");
        }));
        await SignInChecks.Check("a wall clock that stands still does not lengthen a proof's use for calls", () => With(async world =>
        {
            SignInChecks.Require(await world.Renew() is not null, "first");
            world.Clock.Elapse(14 * Second);
            SignInChecks.Require(await world.Renew() is not null && openAi.Attempts == 1, "second, from the same check");
            world.Clock.Elapse(47 * Second);
            SignInChecks.Require((await world.Connect(await world.Announce())).Refusal == GuardRefusal.Unavailable && world.Dials == 0, "opened");
        }));

        await SignInChecks.Check("a new sign-in while the proof is made wins", () => With(async world =>
        {
            world.BeforeConfirmed = () => world.Kept.Keep(Session() with { AccessToken = "access-2" });
            SignInChecks.Require(await world.Renew() is null, "signed for the earlier sign-in");
        }));

        // Starting calls
        await SignInChecks.Check("a call opens only after a general proof, and ends with it", () => With(async world =>
        {
            var permit = await world.Announce();
            SignInChecks.Require((await world.Connect(permit)).Refusal == GuardRefusal.Unavailable && world.Dials == 0, "without a proof");
            SignInChecks.Require(await world.Renew() is not null, "proof");
            world.Clock.Move(5 * Second);
            SignInChecks.Require((await world.Connect(permit)).Refusal is null && world.Dials == 1, "not opened");
            world.Clock.Move(54 * Second);
            SignInChecks.Require(world.Proof.Exit.Find(permit.Dispatch) is not null, "ended early");
            world.Clock.Move(2 * Second);
            SignInChecks.Require(world.Proof.Exit.Find(permit.Dispatch) is null, "lasted longer than the proof");
        }));
        foreach (var (reason, change) in new (string, Func<World, Task>)[]
        {
            ("the proof is over", world => { world.Clock.Move(61 * Second); return Task.CompletedTask; }),
            ("the owner signed out", world => SignOut(world.Kept)),
            ("there is a new sign-in", world => { world.Kept.Keep(Session() with { AccessToken = "access-2" }); return Task.CompletedTask; })
        })
            await SignInChecks.Check($"an earlier proof opens no call when {reason}", () => With(async world =>
            {
                SignInChecks.Require(await world.Renew() is not null, "proof");
                await change(world);
                SignInChecks.Require((await world.Connect(await world.Announce())).Refusal == GuardRefusal.Unavailable && world.Dials == 0, "opened");
            }));
        await SignInChecks.Check("no call opens when the token would end before the call may end", () => With(async world =>
        {
            openAi.Seconds = 400; // Also a renewed token does not last longer.
            SignInChecks.Require(await world.Renew() is not null, "proof");
            SignInChecks.Require((await world.Connect(await world.Announce(500))).Refusal == GuardRefusal.Unavailable && world.Dials == 0, "opened");
            SignInChecks.Require((await world.Connect(await world.Announce(300))).Refusal is null, "a short call was refused");
        }, left: 60));

        await SignInChecks.Check("an earlier proof opens no call after a renewal of the token was lost", () => With(async world =>
        {
            SignInChecks.Require(await world.Renew() is not null, "proof");
            world.Clock.Move(20 * Second);
            openAi.Drop = true; // The next token is asked for, but its answer never comes.
            SignInChecks.Require(await Token(world.Kept) is null && await Status(world.Kept) == GuardSignIn.SignInNeeded, "not lost");
            SignInChecks.Require((await world.Connect(await world.Announce(20))).Refusal == GuardRefusal.Unavailable && world.Dials == 0, "opened");
        }, left: 940));
        await SignInChecks.Check("after a restart no call opens until it is announced again and there is a new proof", () => With(async world =>
        {
            var (running, _) = await world.Start();
            var announced = await world.Announce();
            world.Proof.Exit.CloseAll();
            world.Proof = world.Make(world.Settings); // The restarted guard, with the same sign-in, key and counter.
            SignInChecks.Require(world.Proof.Exit.Find(running.Dispatch) is null && await world.Renew(running) is null, "the call went on");
            SignInChecks.Require((await world.Connect(announced)).Refusal == GuardRefusal.NotPermitted, "still announced");
            var next = await world.Announce();
            SignInChecks.Require((await world.Connect(next)).Refusal == GuardRefusal.Unavailable && world.Dials == 1, "opened without a proof");
            SignInChecks.Require(Payload((await world.Renew())!).Sequence == 2 && (await world.Connect(next)).Refusal is null && world.Dials == 2, "after a new proof");
        }));

        // Continuing calls
        await SignInChecks.Check("a call can last 900 seconds with renewed proofs, and no longer", () => With(async world =>
        {
            var (permit, call) = await world.Start();
            for (var i = 1; i <= 17; i++)
            {
                world.Clock.Move(50 * Second);
                var proof = await world.Renew(permit);
                SignInChecks.Require(proof is not null && call.Renew(proof) == SenderProof.Refusal.None && call.Current, "renewal " + i);
            }
            world.Clock.Move(45 * Second);
            SignInChecks.Require(Payload((await world.Renew(permit))!).ExpiresUnixMs == permit.Deadline.ToUnixTimeMilliseconds(), "not up to the deadline");
            world.Clock.Move(6 * Second);
            SignInChecks.Require(world.Proof.Exit.Find(permit.Dispatch) is null && await world.Renew(permit) is null && !call.Current, "longer");
        }));
        await SignInChecks.Check("the Worker gets the proof through the front door", () => With(async world =>
        {
            var (home, me) = (SignInChecks.Folder(), Confluxor.Worker.Management.PosixPrivateStorage.User);
            await using var door = GuardFrontDoor.Open(home, new(me, me + 1, me + 2),
                new Dictionary<GuardOperation, GuardHandler> { [GuardOperation.Renew] = world.Proof.RenewAsync });
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(Path.Combine(home, GuardFrontDoor.SocketName)));
            await using var stream = new NetworkStream(socket);
            var message = GuardMessages.Write(new GuardRequest("chatgpt", GuardOperation.Renew));
            var length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(length, (uint)message.Length);
            await stream.WriteAsync(length);
            await stream.WriteAsync(message);
            await stream.ReadExactlyAsync(length).AsTask().WaitAsync(20 * Second);
            var reply = new byte[System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(length)];
            await stream.ReadExactlyAsync(reply);
            Good(world.Verifier(), GuardMessages.ReadReply(reply)!.Details!.Value.GetProperty("proof").GetBytesFromBase64());
        }));
        await SignInChecks.Check("a call continues for several proofs, as long as each one is renewed", () => With(async world =>
        {
            var (permit, call) = await world.Start();
            for (var i = 0; i < 5; i++)
            {
                world.Clock.Move(30 * Second);
                var proof = await world.Renew(permit);
                SignInChecks.Require(proof is not null && call.Renew(proof) == SenderProof.Refusal.None && call.Current, "renewal " + i);
                SignInChecks.Require(Payload(proof!).Call == new SenderProof.Call(permit.Dispatch, permit.PermitSha256, permit.Deadline.ToUnixTimeMilliseconds()), "call");
            }
            world.Clock.Move(59 * Second);
            SignInChecks.Require(world.Proof.Exit.Find(permit.Dispatch) is not null, "ended early");
            world.Clock.Move(2 * Second);
            SignInChecks.Require(world.Proof.Exit.Find(permit.Dispatch) is null && !call.Current && await world.Renew(permit) is null, "revived");
        }));
        await SignInChecks.Check("a proof for one call starts no call and extends no other", () => With(async world =>
        {
            var (first, _) = await world.Start();
            var second = await world.Announce();
            await world.Connect(second);
            world.Clock.Move(30 * Second);
            var proof = await world.Renew(first);
            SignInChecks.Require(world.Verifier().Verify(proof!) == SenderProof.Refusal.Call, "starts a call");
            world.Clock.Move(31 * Second);
            SignInChecks.Require(world.Proof.Exit.Find(first.Dispatch) is not null && world.Proof.Exit.Find(second.Dispatch) is null, "calls");
            SignInChecks.Require((await world.Connect(await world.Announce())).Refusal == GuardRefusal.Unavailable, "a new call started");
        }));
        await SignInChecks.Check("a call's proof ends at the permit's deadline", () => With(async world =>
        {
            var (permit, call) = await world.Start(70);
            world.Clock.Move(30 * Second);
            var proof = await world.Renew(permit);
            SignInChecks.Require(Payload(proof!).ExpiresUnixMs == permit.Deadline.ToUnixTimeMilliseconds() && call.Renew(proof) == SenderProof.Refusal.None, "deadline");
        }));
        await SignInChecks.Check("renewal is refused for a call that is not open, and ChatGPT is not asked", () => With(async world =>
        {
            var announced = await world.Announce();
            foreach (var dispatch in new[] { Guid.NewGuid(), announced.Dispatch })
                SignInChecks.Require((await world.Ask(JsonSerializer.SerializeToElement(new { dispatch }))).Refusal == GuardRefusal.NotPermitted, "signed");
            SignInChecks.Require(openAi.Attempts == 0, "asked");
        }));
        await SignInChecks.Check("a failed renewal leaves the call its earlier proof and no more", () => With(async world =>
        {
            var (permit, _) = await world.Start();
            world.Clock.Move(30 * Second);
            openAi.Status = 500;
            SignInChecks.Require(await world.Renew(permit) is null && world.Proof.Exit.Find(permit.Dispatch) is not null, "ended at once");
            world.Clock.Move(31 * Second);
            SignInChecks.Require(world.Proof.Exit.Find(permit.Dispatch) is null, "lasted");
        }));
        await SignInChecks.Check("a call that ends while its proof is made gets none", () => With(async world =>
        {
            var (permit, _) = await world.Start();
            world.BeforeConfirmed = world.Proof.Exit.CloseAll;
            SignInChecks.Require(await world.Renew(permit) is null, "signed for an ended call");
            SignInChecks.Require(File.ReadAllText(Path.Combine(world.KeyHome, GuardProofKey.SequenceName)) == "1", "a number was used");
        }));

        var (passed, failed) = Result;
        Console.WriteLine($"Credential guard proof: {passed} passed, {failed} failed, 0 skipped.");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    private static readonly SenderProof.Binding Example = new(Deployment, null, Hash, Hash, "model-1", "https://api.openai.com/v1/responses", Hash, Hash, Hash, Hash);

    private static string Of(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string Program(string content)
    {
        var home = SignInChecks.Folder();
        File.WriteAllText(Path.Combine(home, "a"), content);
        return home;
    }

    private static void Link(string home, string name) => File.CreateSymbolicLink(Moved(Path.Combine(home, name)), Path.Combine(home, name) + "-moved");

    private static string Moved(string path)
    {
        File.Move(path, path + "-moved");
        return path;
    }

    private static string LinkTo(string path) => File.CreateSymbolicLink(path + "-link", path).FullName;

    private static void Open(Action action)
    {
        try { action(); }
        catch (IOException error) when (error.Message == GuardInstalledFiles.OpenFolder) { return; }
        throw new InvalidOperationException("accepted, or refused for another reason");
    }

    private static void Refuses(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException) { return; }
        throw new InvalidOperationException("accepted");
    }

    private static SenderProof.Payload Payload(byte[] proof) => JsonSerializer.Deserialize<SenderProof.Payload>(
        Convert.FromBase64String(JsonNode.Parse(proof)!["payload"]!.GetValue<string>()), JsonSerializerOptions.Web)!;

    private static byte[] Good(SenderProofVerifier verifier, byte[]? proof)
    {
        SignInChecks.Require(proof is not null, "no proof");
        var refusal = verifier.Verify(proof);
        SignInChecks.Require(refusal == SenderProof.Refusal.None, "refused: " + refusal);
        return proof!;
    }

    /// <summary>One guard with its sign-in, key and made-up installed files, and a verifier that trusts them.</summary>
    private sealed class World : IDisposable
    {
        private readonly Provider openAi;
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly GuardProofKey key;
        internal MovedClock Clock { get; } = new();
        internal GuardSignIn Kept { get; }
        internal GuardProof Proof { get; set; }
        internal GuardProofSettings Settings { get; }
        internal string GuardHome { get; } = Program("guard");
        internal string KeyHome { get; } = SignInChecks.Folder();
        internal DateTimeOffset? Confirmed { get; set; }
        internal Action? BeforeConfirmed { get; set; }
        internal SenderProof.Binding Binding { get; }
        internal int Dials { get; private set; }

        internal World(Provider openAi, int left)
        {
            this.openAi = openAi;
            listener.Start();
            Confirmed = Clock.GetUtcNow().AddDays(-1);
            Kept = new(SignInChecks.Folder(), Clock, openAi.Transport, () => Proof?.Exit.CloseAll());
            Kept.Keep(Session(left));
            var files = SignInChecks.Folder();
            Settings = new(Deployment, "chatgpt-direct", "model-1", Hash, "https://api.openai.com/v1/responses", Program("sender"),
                Path.Combine(files, "helper"), Path.Combine(files, "limit"));
            File.WriteAllText(Settings.TlsHelperFile, "helper");
            File.WriteAllText(Settings.NetworkLimitFile, "limit");
            key = new(KeyHome);
            Proof = Make(Settings);
            Binding = Example with
            {
                AccountSha256 = Of("""["chatgpt-direct","model-1","urn:uuid:11111111-2222-4333-8444-555555555555","client-1","account-1"]"""),
                GuardSha256 = Of(Of("guard") + "  a\n"), SenderSha256 = Of(Of("sender") + "  a\n"),
                TlsHelperSha256 = Of("helper"), NetworkLimitSha256 = Of("limit")
            };
        }

        internal GuardProof Make(GuardProofSettings settings, Func<int, DateTimeOffset?>? confirmed = null) => new(settings, GuardHome, key, Kept, confirmed ?? (_ =>
        {
            BeforeConfirmed?.Invoke();
            return Confirmed;
        }), Clock, openAi.Transport, async token =>
        {
            Dials++;
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(listener.LocalEndpoint, token);
            return socket;
        });

        internal SenderProofVerifier Verifier() => new(new(key.PublicKey, Convert.ToHexString(SHA256.HashData(key.PublicKey)), Binding), Clock);

        internal Task<GuardReply> Ask(JsonElement? details) => Proof.RenewAsync(new("chatgpt", GuardOperation.Renew, details), default).WaitAsync(25 * Second);

        internal Task<byte[]?> Renew() => Renew(null);

        internal async Task<byte[]?> Renew(GuardPermit? permit)
        {
            GuardReply reply;
            try { reply = await Ask(permit is null ? null : JsonSerializer.SerializeToElement(new { dispatch = permit.Dispatch })); }
            catch (IOException) { return null; } // The front door answers this with "unavailable".
            return reply.Refusal is null ? reply.Details!.Value.GetProperty("proof").GetBytesFromBase64() : null;
        }

        internal async Task<GuardPermit> Announce(int seconds = 900)
        {
            var deadline = Clock.GetUtcNow().AddSeconds(seconds).ToUnixTimeMilliseconds();
            var permit = new GuardPermit(Guid.NewGuid(), Hash, DateTimeOffset.FromUnixTimeMilliseconds(deadline));
            SignInChecks.Require((await Proof.Exit.AnnounceAsync(new("chatgpt", GuardOperation.Announce, JsonSerializer.SerializeToElement(
                new { dispatch = permit.Dispatch, permitSha256 = Hash, permitDeadlineUnixMs = deadline })), default)).Refusal is null, "announce");
            return permit;
        }

        internal Task<GuardReply> Connect(GuardPermit permit) => Proof.Exit.ConnectAsync(new("chatgpt", GuardOperation.Connect,
            JsonSerializer.SerializeToElement(new { dispatch = permit.Dispatch, permitSha256 = permit.PermitSha256 })), default);

        internal async Task<(GuardPermit, SenderProofCall)> Start(int seconds = 900)
        {
            var verifier = Verifier();
            Good(verifier, await Renew());
            var permit = await Announce(seconds);
            var call = verifier.StartCall(new(permit.Dispatch, permit.PermitSha256, permit.Deadline.ToUnixTimeMilliseconds()));
            SignInChecks.Require((await Connect(permit)).Refusal is null && call is not null, "start");
            return (permit, call!);
        }

        public void Dispose()
        {
            Kept.Dispose();
            key.Dispose();
            listener.Dispose();
        }
    }
}
