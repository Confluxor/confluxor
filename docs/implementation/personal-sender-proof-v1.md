# Personal sender proof, version 1

Status: built and tested offline, disabled by default ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). The guard signs these proofs, and the sender checks them. Nothing installs the guard or this sender yet, the Worker does not ask for proofs yet, and nothing here is live acceptance.

The **guard** signs a short proof that the ChatGPT sender is still trustworthy. The **Worker** and the **sender** check it. The shared code is `src/Confluxor.Worker/Inference/SenderProof.cs`. It uses only the .NET base library, so the guard can compile the same file instead of copying the rules.

There are two kinds of proof:

- A **general proof** allows a call to start. Its `call` is `null`.
- A **call proof** lets one call that already started continue. Its `call` names that call. It can never start a call.

## Envelope

UTF-8 JSON, at most 4,096 bytes, with exactly these fields:

| Field | Value |
| --- | --- |
| `version` | `1` |
| `algorithm` | `"ES256"` |
| `payload` | Base64 of the exact payload bytes, at most 2,048 bytes |
| `signature` | Base64 of the 64-byte signature (`r` then `s`, IEEE P1363) over the payload bytes, ECDSA P-256 with SHA-256 |

The envelope has the same shape as the existing signed route evidence. The `purpose` field in the payload keeps the two apart. The guard's signing key must not be used for anything else.

## Payload

UTF-8 JSON without spaces, with every field present, in this order:

| Field | Meaning |
| --- | --- |
| `version` | `1` |
| `purpose` | `"confluxor-personal-sender-proof-v1"` |
| `binding` | What the proof is about, see below |
| `ownerConfirmedUnixMs` | When the owner last confirmed the app limit and "credits off" |
| `sequence` | 1 to 9007199254740991, one counter for all proofs of the installation |
| `observedUnixMs` | When the ChatGPT check behind this proof finished |
| `expiresUnixMs` | End of the proof, at most 60,000 ms after `observedUnixMs` |
| `call` | `null`, or the call that this proof continues |

`binding`, in this order:

| Field | Meaning |
| --- | --- |
| `deployment` | Installation ID, a lowercase GUID with hyphens |
| `profile` | Named profile, or `null` for the default installation |
| `routeSha256` | Stable route identity. It stays the same when a proof or access token is renewed |
| `accountSha256` | Stable ChatGPT account binding (today's `SubscriptionGrantBindingSha256`) |
| `model` | Exact model name |
| `destination` | Exact `https` address of the call, without user, query or fragment |
| `guardSha256`, `senderSha256` | Manifest hash of each installed program folder |
| `tlsHelperSha256` | Hash of the TLS helper file |
| `networkLimitSha256` | Hash of the installed network limit file |

`call`, in this order:

| Field | Meaning |
| --- | --- |
| `dispatch` | Dispatch ID, a lowercase GUID with hyphens |
| `permitSha256` | Hash of the exact signed permit payload bytes |
| `permitDeadlineUnixMs` | Deadline in that permit |

Rules for values:

- Every hash is SHA-256 as 64 **uppercase** hex characters. Today's `StableBuildRoute()` returns lowercase, so convert it.
- `deployment` and `dispatch` are never the all-zero GUID.
- `profile` has 1 to 32 characters from `a-z`, `0-9` and `-`. The installer's own profile rules are stricter and still apply.
- `model` has 1 to 128 characters from `A-Z`, `a-z`, `0-9` and `-._:/`.
- `destination` has at most 256 characters from `A-Z`, `a-z`, `0-9` and `-._~:/%`. It is written in normal form: lowercase host, no `:443`, a `/` after the host even without a path, no `.` or `..` path parts and only valid `%XX` escapes. IPv6 addresses are not supported.
- Every time is a whole number of milliseconds since 1970 in UTC, from 1 to 253402300799999 (end of the year 9999).
- A manifest hash covers the text made of one line per file, `HASH`, two spaces, the path relative to the folder with `/`, and a newline. Lines are sorted by the bytes of the path. A link in the folder is an error.
- The verifier writes the payload again from the parsed values and requires identical bytes. A missing, extra, repeated, reordered or differently written field is therefore refused.

The access token, account ID, prompt and permit contents are never in a proof.

## What the verifier needs

The guard's P-256 public key, its pinned hash and the expected `binding`. The key is a DER SubjectPublicKeyInfo that names the curve and holds the uncompressed point, which is what .NET exports. The verifier keeps its own copy. They must come from installer-owned files that the owner's account cannot change. Without this configuration the verifier is **disabled and refuses every proof**. No setting turns it on yet.

## What the verifier refuses

| Reason | Cases |
| --- | --- |
| `Disabled` | No trust configuration, or one whose key does not match its pin |
| `Malformed` | Wrong size, version, algorithm, purpose, field, order or value |
| `Signature` | Altered payload, or signed with another key |
| `Binding` | Another installation, profile, route, account, model, destination, program or network limit |
| `Duration` | Longer than 60 seconds, zero or negative length, or a call proof that ends after its permit deadline |
| `NotYetValid` | Observed or confirmed in the future |
| `Expired` | The current time is at or after `expiresUnixMs` |
| `OwnerConfirmation` | The owner's confirmation is more than 30 days old |
| `Sequence` | A new proof needs a higher `sequence` than the last accepted proof. The same number with different contents is also refused. The time does not decide the order, because a corrected clock can give a newer proof an earlier `observedUnixMs` |
| `Call` | A call proof used to start a call, a general proof used to continue one, or a proof for another dispatch, permit or deadline |
| `Lapsed` | A call proof that arrives after the call's previous proof expired, or after the permit deadline. The call can never be revived |

`StartCall` also returns nothing when no general proof is current, when the permit deadline has passed or is more than 900 seconds away, when this verifier already started the same dispatch, or when `StartCall` was asked for that dispatch past its permit deadline, even before the first proof. It remembers those dispatches until it restarts, so no clock change can make one usable again. After such a refusal, a new attempt needs a new dispatch. A refusal only because no general proof was current does not use up the dispatch.

The time rules, including the 30 days, are checked again when a call starts and every time `Current` is read. The verifier uses the clock together with a running-time counter and takes the later of the two. Moving the clock back therefore does not lengthen an accepted proof or a call. Mac sleep counts as soon as the verifier or one of its calls has read the clock after it. It then counts for the last accepted proof and for every running call, and setting the clock back later does not undo that. A general proof that the verifier once saw expired, or past the 30 days, stays refused as `Expired`. So does every older one, and no call can start on it. Calls that already run on an older proof keep their own time. A general proof from another ChatGPT check is judged by the clock alone, so that correcting a wrong clock does not block the route. A running call keeps its own time instead: after a large correction it ends when its last proof expires, and a new call can start.

Reading the same valid proof again is allowed. The last accepted number is held in memory, so after a restart an old proof is limited only by its 60-second window on the system clock.

**Remaining limit.** A general proof with a higher number that was held back and that this verifier never read can be accepted if the clock is set back into its 60 seconds. This ends when a newer proof is accepted. After a restart the same holds for any earlier proof. The risk is limited: on a normally configured Mac the clock changes only through an administrator or network time, and such a proof alone opens no connection. The guard must judge its own connections by its own proofs and a monotonic timer, and open nothing after a restart until it has signed a new proof.

## For the guard

- Validity counts from the ChatGPT check, not from signing. When several requests share a check, later proofs have less time left.
- Save the new `sequence` durably before a proof leaves the guard. Gaps are fine. Reuse is not, also after a clock correction or a restart.
- Number proofs in the order of their ChatGPT checks. A proof must never get a higher `sequence` than a proof from a later check. The verifier orders proofs by `sequence` alone and cannot notice a mistake here.
- Known limit: restoring an old copy of the guard's private folder, for example from a backup, can repeat numbers. The guard cannot notice this. The restore procedure must therefore keep the sender closed, as the design requires, and restart the Worker and the sender.
- Apart from `call`, sign only facts that the guard measured or read from installer-owned files. Take the dispatch ID, permit hash and permit deadline from the Worker's announcement, after the sender named the same dispatch and hash in `connect`.
- Refuse `announce` for a permit deadline that has passed or is more than 900 seconds away.
- The access token must cover the whole call. The proof does not carry the token's expiry, so the guard refuses `connect` when the token would end before the permit deadline.
- `expiresUnixMs` of a call proof is the earlier of 60 seconds after the check and the permit deadline.
- Close the connection when the latest proof for the call expires. Use a monotonic timer, so that a clock change cannot extend it.
- `SenderProof.Sign` applies the same value rules as the verifier. It also refuses a proof that could never be valid: one whose confirmation is not before `expiresUnixMs`, or was already more than 30 days old at `observedUnixMs`.

## For whoever builds the renewal

This part is not built here. It is item 3 in the design.

- **Before a call:** ask for a new general proof when less than 40 seconds are left, then call `Verify`. If renewal fails, send nothing, pause the Build and return `AuthorityRenewalPending`.
- **Before the Worker sends a call:** send `announce` to the guard with the dispatch ID, permit hash and permit deadline, after building the exact permit bytes and before `StartQualifiedOperationAsync` in `DedicatedSubscriptionHandoff.SendAsync`. If the guard refuses, nothing was sent and the Build waits.
- **When a call starts:** call `StartCall` with the dispatch, permit hash and deadline right after a general proof was accepted. That proof covers the start of the call.
- **During a call:** check every second. When the call's own proof has less than 30 seconds left, ask the guard to renew with the dispatch ID, but only while the Build, its grant and the provider are authorised. The guard then keeps the call's connection open longer. The sender does not get this proof. Until the sender has connected, the guard answers `not-permitted`. Ask again and do not stop the call for that.
- **Until the stage has finished:** also keep the general proof fresh, including the checks after the call. The Worker's own checks need it.
- **End of a call:** the guard alone ends a running call when the call's last good proof expires. One refused renewal does not end the call by itself. `SenderProofCall.Renew` exists and is tested, but in version 1 no program uses it.
- Each call tracks its own sequence, because proofs for different calls share one counter and can arrive in any order.
- `routeSha256` must not change on renewal. A changed route is another route, not a renewal.
- The proof does not replace the checks for withdrawal, sign-out, cancellation, the grant, the one-use permit or funding. A stopped call stays uncertain, keeps its cost hold and is never resent.

## Checks

```bash
dotnet run -c Release --project tests/independent/sender-proof/SenderProofChecks
```

They use synthetic values and no network, credential or installation, and do not depend on macOS. `example-v1.json` beside them holds one signed general proof and one signed call proof with their public key. Another implementation can test against it. The checks are not yet in the registered test inventory, which needs owner approval.
