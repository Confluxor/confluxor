# Personal credential guard

Status: built and tested offline against a simulated OpenAI ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). No package installs the guard yet. The [setup program](personal-sender-setup.md) can. Its first part, with the hidden accounts and the guard's service, passed its checks as an administrator in a virtual Mac with macOS 27.3.1. It has not run on a real Mac. No real ChatGPT account was used. **Without the certificate lists it cannot connect to the real OpenAI**, and with them that was never tried, see [known limit](#known-limit-certificate-revocation). The [sender](personal-sender.md) has the code that uses it. The Worker does not ask it for proofs yet, and the portal does not use it yet.

The **guard** is a separate small program for a personal Mac. It keeps the ChatGPT sign-in, signs the short sender proof and is meant to be the sender's only way out to OpenAI. Its code is in `src/Confluxor.CredentialGuard`. It does not load the Worker or its database client. It compiles two existing source files for the private file checks, and the [proof format](personal-sender-proof-v1.md) that the Worker and the sender also use.

## Who may ask for what

The guard listens on one private socket, `guard.sock`. Any account can connect, but the kernel tells the guard which account is calling. The caller cannot choose that value.

| Operation | Owner's account (Worker, owner's tools, later the portal) | Sender's account | Any other account, root included |
| --- | --- | --- | --- |
| `announce`, `renew`, `sign-in`, `confirm`, `cancel`, `status`, `sign-out`, `challenge`, `approve`, `decline` | Allowed | `not-permitted` | Disconnected |
| `token`, `connect` | `not-permitted` | Allowed | Disconnected |

The Worker and the owner's tools share one account, so the guard cannot tell them apart. A sign-in and a confirmation therefore also need the owner's Touch ID or password.

## Messages

One connection carries one request and one reply. Each is a 4-byte big-endian length and then UTF-8 JSON of 1 to 32,768 bytes.

```json
{"version": 1, "provider": "chatgpt", "operation": "status"}
{"version": 1, "refused": "unavailable"}
```

- `details` must be an object. Each operation defines and checks its own. `status` and `token` take none and refuse even an empty object.
- A reply without `refused` means the operation was done. The reasons are `invalid-request`, `not-permitted`, `busy`, `outdated`, `conflict` and `unavailable`. `outdated` and `conflict` mean that the guard is well and the request does not fit the present state. `busy` means only that all places are taken.
- An unknown, missing, repeated or differently written field is refused.
- `provider` lets [issue #45](https://github.com/Confluxor/confluxor/issues/45) add others later. Only `chatgpt` is accepted.

## Limits

- The whole request must arrive within 5 seconds, and the caller must take its answer within 5 seconds.
- Each account has its own 8 places. Extra requests get `busy`, and the owner's requests cannot use the sender's places. Other accounts are disconnected at once, so a flood of connections does not pile up in the guard.
- An error inside an operation gives the caller only `unavailable`. The guard's log gets the kind of error, never its text.

## The way out

A call needs two callers. The Worker announces it, and then the sender names the same call:

```json
{"version": 1, "provider": "chatgpt", "operation": "announce", "details": {"dispatch": "GUID", "permitSha256": "HASH", "permitDeadlineUnixMs": 0}}
{"version": 1, "provider": "chatgpt", "operation": "connect", "details": {"dispatch": "GUID", "permitSha256": "HASH"}}
```

The hash has 64 capital hexadecimal characters. After a `connect` reply without `refused`, the same connection carries the call: the sender starts TLS on it, and the guard passes the encrypted bytes on.

- **Fixed address:** always `api.openai.com`, port 443. No message or setting can change it.
- **Announced first:** the sender alone cannot open a call. The permit's deadline must be in the future and at most 900 seconds away.
- **Short wait:** an announcement that the sender does not use within 60 seconds is forgotten. At most 16 can wait. More get `busy`. A call that had no valid proof goes back to waiting, so up to 4 more are possible for a short time.
- **Proof first:** the guard opens nothing unless a current proof of at most 60 seconds allows the call.
- **One call, one connection:** the guard remembers each used dispatch, also after the call ended. After a restart it opens nothing until the Worker announces a call again. The sender's own permit ledger keeps its one-use rule on disk.
- **Four calls at once** at most, so the sender always has places left to ask for a token.
- **End of a call:** when either side leaves, the proof expires without a renewal, the permit's deadline passes, the owner signs out, or the guard stops. The guard notices an expired proof within a quarter of a second. An ended call cannot be revived.
- **Two clocks:** the wall clock can be set back, and the elapsed-time counter stands still while a Mac sleeps. The call ends when either one says so.

The guard never receives the permit or the prompt, and it cannot read the encrypted call. It does not check the permit's signature: the sender makes that signature itself, so it would prove nothing more than the kernel's answer that the sender is calling. The sender still checks the whole permit.

The Worker and other programs under the owner's account look the same to the guard. A hostile program there, together with a compromised sender, could announce a call. That is a known limit of the design.

libcurl's private-socket option starts TLS at once and cannot ask `connect` first. The sender should open the connection, ask `connect`, and then hand the connected socket to libcurl with `CURLOPT_OPENSOCKETFUNCTION` and `CURL_SOCKOPT_ALREADY_CONNECTED`. A small trial with the libcurl of macOS worked, including the certificate check. The product's own library now does this and was tested offline ([details](personal-sender-connection.md)).

## The kept sign-in

The guard keeps the ChatGPT sign-in in one file, `chatgpt.json`, in its own private folder. It refuses a folder or file that another account may read, that has extra macOS access rules, or that is a link. Only the sign-in exchange below puts one there.

The sender's `token` returns `accessToken` and `expiresUnixMs`. The refresh token and the account never leave the guard.

**Renewal** happens when the sender asks for a token that has less than 930 seconds left: the longest call plus 30 seconds. A token that never lasts that long is renewed at half its life. Requests at the same moment share one renewal, which takes at most 10 seconds. The request goes only to `https://auth.openai.com/api/accounts/oauth/token` and has the same fields as the Worker's today.

OpenAI replaces the refresh token at each renewal, so sending the old one twice is not safe. The guard therefore saves a note in the file before it sends:

- **OpenAI did not use the token** (no connection, a wrong certificate, or answer 429): the sign-in is kept. The next try waits 15 seconds, then longer each time, up to 5 minutes. The current token is still given out until it ends.
- **Anything else** (refused, no answer, or an answer that breaks a rule): the state is `sign-in-needed`. The old token is not used and nothing is sent again, also after a restart. The Worker's current sign-in follows the same rule.
- **The guard stops:** it first lets a running renewal finish, for at most 10 seconds.
- **The clock is set back:** the next try still comes, because the elapsed time counts too.

**Sign-out** forgets the sign-in at once, writes a small note (`chatgpt-signing-out.json`), ends every open call, waits until they are closed, ends the session at OpenAI, and then removes the file and the note. Until then the state is `signing-out`. If a file cannot be removed, the guard tries again every second. If the guard stops in between, the note makes the next start finish the sign-out first. It does not wait for a renewal, and a late answer cannot bring the sign-in back.

**The session at OpenAI:** the guard reads `https://auth.openai.com/.well-known/openid-configuration` and sends the refresh token to the `revocation_endpoint` that it names. It accepts only an address on that same host. A failure that may pass, such as no connection, is tried again for at most 10 seconds in all. If OpenAI does not confirm, the guard still removes the sign-in and reports `unconfirmed`. The owner should then disconnect the app in ChatGPT's settings. During or after an unclear renewal the guard no longer knows the right token, so it sends nothing and reports `unconfirmed`. A new sign-in in place of an earlier one does not end the earlier session.

**Known limit:** when the private folder cannot be written, the guard cannot note that a new sign-in failed or that a sign-out began. If it then restarts, it goes on from what was last saved. After a sign-out that it could not note, the earlier sign-in is back, and the owner must sign out again. After a failed sign-in with no earlier one, the status is `signed-out` with the answer of the last sign-out that was saved. The token of the failed sign-in was not saved, but its session may stay open at OpenAI until it expires, so the owner should disconnect the app in ChatGPT's settings.

## The owner's requests

The portal's requests reach the guard through the Worker ([issue #45](https://github.com/Confluxor/confluxor/issues/45)). Every accepted one returns the status.

| Request | `details` |
| --- | --- |
| `status` | None |
| `sign-in`, `confirm`, `sign-out` | `{"operation": "GUID", "revision": "HEX"}`: a new number for the request, and the revision that the page shows |
| `cancel` | `{"operation": "GUID"}`: the `sign-in` to cancel. A `confirm` cannot be cancelled |

| Status field | Meaning |
| --- | --- |
| `revision` | 64 lowercase hex characters, made at random. Changes with the state, the sign-in, the confirmation and the open request. A renewed token does not change it. After a restart it is always new |
| `state` | `signed-out`, `signed-in`, `confirmation-needed`, `sign-in-needed` or `signing-out` |
| `confirmBy` | Until when the confirmation counts, as Unix milliseconds. Only for `signed-in` |
| `attempt` | The open request: its `kind`, which is `sign-in` or `confirm`, its `operation` and its `deadline` as Unix milliseconds, or null |
| `lastAttempt` | The last finished one: its `kind`, its `operation` and its `result`, which is `completed`, `cancelled`, `timed-out`, `declined`, `different-account` or `failed`, or null |
| `remoteSignOut` | Whether OpenAI confirmed the end of the session at the last sign-out: `confirmed` or `unconfirmed`. Null without a sign-out. It stays until the next sign-in, also after a restart. While the state is `signing-out` or `sign-in-needed` it is null |

- **The same number again** returns the present status and starts nothing. A number that belonged to another kind of request gets `conflict`. The guard remembers the last 256 numbers, only in memory.
- **An old revision** gets `outdated`, so an old page cannot sign out a newer sign-in.
- **One request at a time.** A second `sign-in` or `confirm`, and any change during a sign-out, gets `conflict`. So does a `confirm` without a sign-in. A sign-out ends an open request.
- **An unfinished sign-in changes nothing.** The earlier one stays. A `cancel` that comes just after the end undoes nothing. A `cancel` for a `confirm`, a sign-out or an unknown number gets `conflict`. An open `confirm` ends with the owner's answer, after 3 minutes, with a sign-out, or as `failed` when its sign-in is lost.
- The answers never hold a token, a link, an email, an account or a file path.

## The owner's approval

`sign-in` and `confirm` only open a request. The owner's helper then asks for Touch ID or the password and signs exactly one question. The exact formats are in the description of the helper, which is a separate piece of work.

| Request of the helper | `details` | Answer |
| --- | --- | --- |
| `challenge` | `approval` (`sign-in` or `confirm`) and `operation` | `payload`: the question, as base64 |
| `approve` | The signed question | For `sign-in` the `link` for the browser. For `confirm` nothing |
| `decline` | `nonce` | Nothing. The request ends as `declined` |

- The owner has 3 minutes, and each question lasts 2 minutes, on both clocks. A newer question replaces an earlier one.
- The signature must fit the owner's public key from the settings, and the question must be the waiting one byte for byte. It counts once.
- **`confirm`** shows the email of the signed-in ChatGPT account. The guard saves the time of the question with that sign-in. It counts for 30 days. A new sign-in, also with the same account, needs a new one. Without it no proof is signed.
- The Worker and the owner's helper run under the same account, so the guard cannot tell them apart. Another program of the owner could ask for a question, but it cannot sign it.

## Signing in

After the owner's approval the guard opens a return address on this computer, `http://127.0.0.1:PORT/auth/callback`, and only then gives the link to the helper. The address is open for at most 5 minutes and closes when the request ends. Any local program can call it. A wrong call changes nothing, and one that says nothing does not hold up the browser. The page that the browser shows has a fixed text.

1. The guard makes the address for the browser, with the same fields as the Worker's today. It keeps the secret half (the PKCE verifier) to itself, so a code that another program sees is useless alone.
2. The browser's return must match the waiting sign-in exactly. A wrong call is ignored and does not end it. A sign-in works once, for five minutes, also when the clock is set back, and a newer one replaces it. A program of the owner that has seen the link can still answer first and so end this one sign-in. The owner then starts again.
3. The guard exchanges the code and checks the returned identity: signature, issuer, client, nonce and times. The identity must also have an email that OpenAI marks as verified, because the owner confirms by it. Whether the real answer has both fields is still to be shown. The account itself is recognised by its identifier, not by the email.
4. It saves the result, together with this installation's registration (client) at OpenAI. Until the identity proves the client, the guard keeps it only in memory, because any local program can send one. After a failed first sign-in OpenAI may therefore make a new registration. A failed sign-in leaves the earlier one as it was. A sign-out during a sign-in wins.

**The same account:** a second file, `chatgpt-account.json`, stays after a sign-out. It holds this installation's registration at OpenAI and a hash of the account, never its name or a token. Another account is refused. If this file is damaged, missing or does not match, the guard uses no sign-in, and a damaged one also stops new sign-ins.

**Another account** needs an administrator's approval. This part is a proposal and can still change. Root writes a small file that the guard only reads:

```json
{"version": 1, "purpose": "confluxor-chatgpt-account-change-v1", "installation": "urn:uuid:GUID", "id": "GUID", "issuedUnixMs": 0}
```

The file and its folder must belong to root, and nobody else may be able to write them. A shared folder such as `/tmp` is refused. The approval must name this installation and be less than 10 minutes old. It works once: the guard remembers the last used approval. The change ends all open calls, even when saving the new sign-in fails. No command writes this file yet, and the program does not read it yet.

## The ChatGPT check

Before the guard signs a proof, it asks ChatGPT whether the kept sign-in can still use the model. This is the same question the Worker asks today: `GET https://api.openai.com/v1/models`, where the model must appear exactly once with `"visibility": "list"`. Only that answer counts as a yes.

- **At most once in 15 seconds.** All waiting requests share one check. A caller that leaves does not stop it for the others. Within 15 seconds the last answer is used again, with its own time, so the later proof is shorter.
- **After failures it waits longer:** 15, 30, 60, 120 and 240 seconds, then 5 minutes. A success or a new sign-in ends the long wait.
- **An answer belongs to one sign-in.** It does not count after a sign-out or for a new sign-in.
- **A failed check keeps the sign-in.** It only means that no new proof can be signed.
- **No silent repeats:** .NET may send a request again by itself after a dropped connection. The guard allows one connection for each check and each renewal.

The guard uses ordinary certificate checks here. The Worker's optional settings for a pinned root certificate and revocation list (`CONFLUXOR_CHATGPT_OAUTH_*`) are not supported in the guard yet.

### Known limit: certificate revocation

By default the guard refuses a certificate when the system cannot tell whether it was revoked. On macOS and Ubuntu that is the case today for `auth.openai.com` and `api.openai.com`, as in [issue #46](https://github.com/Confluxor/confluxor/issues/46). Their issuers only publish lists, and the guard does not download any. On Ubuntu, any certificate is refused when no current list is already stored on the computer. So the guard cannot sign in, renew, check the model or confirm a sign-out at OpenAI. Without the model check it signs no proof, and no call can start.

The check stays on. With the optional setting `revocationListDirectory`, the guard reads the issuers' [stored lists](certificate-lists.md) from that folder and checks them like the Worker does for sign-in ([issue #46](https://github.com/Confluxor/confluxor/issues/46)). This covers every connection that the guard itself makes. The encrypted calls that it only passes on are checked by the sender. The guard downloads no list. A [separate command](certificate-lists.md#refresh-command) stores them. The [setup](personal-sender-setup.md#the-certificate-lists) writes this setting and lets macOS run the command regularly. The setting was tested offline on Linux and macOS, never with the real OpenAI.

- **When a list counts:** the guard reads the files for each new connection, so a new list needs no restart.
- **Without a usable list** for the server's or its issuer's certificate, the guard refuses the connection before it sends anything. That includes a missing, expired, changed or foreign list.

## The signed proof

The guard signs the short [sender proof](personal-sender-proof-v1.md). The Worker asks for it with `renew`:

```json
{"version": 1, "provider": "chatgpt", "operation": "renew"}
{"version": 1, "provider": "chatgpt", "operation": "renew", "details": {"dispatch": "GUID"}}
{"version": 1, "details": {"proof": "BASE64"}}
```

- **Without details** the proof is general: calls may start with it, both at the sender and at the guard's own exit.
- **With a dispatch** the proof continues that one open call. The guard keeps the call's connection open as long as this proof is valid. A call that is not open gets `not-permitted`, and ChatGPT is not asked.
- **No facts from the caller.** Any other field is refused.
- `proof` is the base64 of the exact bytes for the verifier.

The guard signs only when ChatGPT confirmed the model, the owner's confirmation for this sign-in is at most 30 days old, and all files can be measured. Otherwise the answer is `unavailable`.

- **Times:** a proof ends 60 seconds after the ChatGPT check, not after signing. It ends earlier at the permit's deadline, or when the confirmation becomes 30 days old. The guard's own exit follows the proof on both clocks.
- **Order:** the guard makes one proof at a time and asks ChatGPT only when it is a request's turn. A higher number therefore never has an older check.
- **No proof, and no number used:** when the access token is over, also within the 15 seconds, when the clock was set back to before the check or the confirmation, or when the call has already ended.
- **Files:** for each new ChatGPT check, the guard measures its own folder, the sender's folder, the TLS helper and the network limit. It has no expected values. A changed file gives another hash, which the verifier refuses. A link, a file that others may change, a file directly in a folder where others may add files (such as `/tmp`, also when root owns it), or an empty folder gives no proof. `/Applications` is refused too, because administrators may write there. The installer must use a folder that only root can change.
- **Account:** the hash is today's grant binding of the Worker, computed from the kept sign-in.
- **Starting a call** also needs an access token that lasts until the permit's deadline.
- **After a restart** no call can start until the Worker asks for a general proof again. After a sign-out or a new sign-in the earlier proof opens nothing at the guard's exit.

**The key** and the counter are in their own private folder: `proof-key`, `proof-key.pub` and `proof-sequence`. The first start makes them. The installer must give the public key to the Worker and the sender in a file that the owner's account cannot change. Each number is on the disk before its proof leaves the guard. After a sudden power loss, the Mac's disk may still lose the last write, because the shared storage code uses `fsync` and not `F_FULLFSYNC`. A number could then be used twice. As after restoring an old copy, the Worker and the sender must be restarted. If one of the files is damaged or does not match, the guard does not start. If `proof-key` is lost, the guard makes a new key, which nobody trusts until the installer pins it.

**The account hash** is not known before the first sign-in. So the Worker and the sender get it from the route file that [`sender-setup finish`](personal-sender-setup.md#the-first-sign-in) writes after it. A change of account needs a new setup.

## Starting

`Confluxor.CredentialGuard serve SETTINGS` reads a JSON file with `version`, `ownerUserId`, `senderUserId`, `guardUserId`, `socketDirectory`, and these four, which belong together:

| Field | Content |
| --- | --- |
| `signInDirectory` | The private folder of the sign-in |
| `ownerApprovalKey` | The public key of the owner's helper: the uncompressed P-256 point of 65 bytes as base64url |
| `proofKeyDirectory` | The private folder of the proof key |
| `proof` | What the installer fixes for the proof: `deployment`, `provider`, `model`, `routeSha256`, `destination`, `senderDirectory`, `tlsHelperFile`, `networkLimitFile` and optionally `profile` |

The same program has the administrator's [emergency stop](personal-sender-emergency-stop.md), `withdraw` and `reactivate`.

`revocationListDirectory` is optional and off by default. It is the full path of the folder with the [revocation lists](#known-limit-certificate-revocation), and needs the four. The guard refuses to start when the folder is missing, is a link, or lets its group or others write. It does not check the owner. The setup gives the folder to root. The lists may come later.

Without all four, every operation is `unavailable`. The guard refuses to start when:

- the settings are invalid or have only some of the four, accounts other than root and the guard can change them, or others may add files to their folder;
- it runs under another account than `guardUserId`, or the three accounts are not different, or one is root;
- .NET diagnostics are not switched off with `DOTNET_EnableDiagnostics=0`;
- another account can write to the socket's folder or a folder above it, or a link is in the path. A root-owned shared folder such as `/tmp` is accepted only above the socket's folder;
- another guard already uses the folder;
- the sign-in folder or the key folder is not private, or another guard uses it;
- a file for the proof cannot be measured.

## Checks

```bash
python3 -I -B tests/independent/credential-guard/test_front_door.py
```
```bash
python3 -I -B tests/independent/credential-guard/test_exit.py
```
```bash
python3 -I -B tests/independent/credential-guard/test_sign_in.py
```
```bash
python3 -I -B tests/independent/credential-guard/test_model_check.py
```
```bash
python3 -I -B tests/independent/credential-guard/test_new_sign_in.py
```
```bash
python3 -I -B tests/independent/credential-guard/test_proof.py
```
```bash
python3 -I -B tests/independent/credential-guard/test_portal.py
```
```bash
python3 -I -B tests/independent/credential-guard/test_revocation_lists.py
```

They run offline as the current user with the real kernel identity. "OpenAI" is a TLS server on the same computer, and every credential is made up. The revocation list checks also put the guard's parts together from a settings file, with the same code as the program: with the lists they sign in, renew, check the model and sign out, and without them nothing is sent. They cannot use two accounts at once, so the full separation is still to be shown by the experiment and the installed checks.
