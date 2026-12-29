# Personal credential guard

Status: front door, exit, kept sign-in, ChatGPT check and the sign-in exchange only ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). Nothing installs or starts the guard. The program does not offer signing in yet, so it holds no credential, and it signs nothing yet. The program does not switch the exit on, because no signed proof can allow a call yet. The hidden accounts it needs are still to be proven on an isolated test Mac.

The **guard** is a separate small program for a personal Mac. When complete, it will keep the ChatGPT sign-in, sign the short sender proof and be the sender's only way out to OpenAI. Its code is in `src/Confluxor.CredentialGuard`. It does not load the Worker or its database client. It compiles two existing source files for the private file checks.

## Who may ask for what

The guard listens on one private socket, `guard.sock`. Any account can connect, but the kernel tells the guard which account is calling. The caller cannot choose that value.

| Operation | Owner's account (Worker, owner's tools, later the portal) | Sender's account | Any other account, root included |
| --- | --- | --- | --- |
| `announce`, `renew`, `sign-in`, `status`, `sign-out` | Allowed | `not-permitted` | Disconnected |
| `token`, `connect` | `not-permitted` | Allowed | Disconnected |

The Worker and the owner's tools share one account, so the guard cannot tell them apart. A new sign-in will therefore also need the owner's Touch ID or password.

Until an operation is built, the guard answers it with `unavailable`.

## Messages

One connection carries one request and one reply. Each is a 4-byte big-endian length and then UTF-8 JSON of 1 to 32,768 bytes.

```json
{"version": 1, "provider": "chatgpt", "operation": "status"}
{"version": 1, "refused": "unavailable"}
```

- `details` must be an object. Each operation defines and checks its own. `status`, `sign-out` and `token` take none and refuse even an empty object.
- A reply without `refused` means the operation was done. The reasons are `invalid-request`, `not-permitted`, `busy` and `unavailable`.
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

| Operation | Answer |
| --- | --- |
| `token` | `accessToken` and `expiresUnixMs`. The refresh token and the account never leave the guard |
| `status` | `state`: `signed-in`, `signed-out` or `sign-in-needed` |
| `sign-out` | No details |

**Renewal** happens when the sender asks for a token that has less than 930 seconds left: the longest call plus 30 seconds. A token that never lasts that long is renewed at half its life. Requests at the same moment share one renewal, which takes at most 10 seconds. The request goes only to `https://auth.openai.com/api/accounts/oauth/token` and has the same fields as the Worker's today.

OpenAI replaces the refresh token at each renewal, so sending the old one twice is not safe. The guard therefore saves a note in the file before it sends:

- **OpenAI did not use the token** (no connection, a wrong certificate, or answer 429): the sign-in is kept. The next try waits 15 seconds, then longer each time, up to 5 minutes. The current token is still given out until it ends.
- **Anything else** (refused, no answer, or an answer that breaks a rule): the state is `sign-in-needed`. The old token is not used and nothing is sent again, also after a restart. The Worker's current sign-in follows the same rule.
- **The guard stops:** it first lets a running renewal finish, for at most 10 seconds.
- **The clock is set back:** the next try still comes, because the elapsed time counts too.

**Sign-out** forgets the sign-in, ends every open call and then removes the file. It does not wait for a renewal, and a late answer cannot bring the sign-in back. If the file cannot be removed, the answer is `unavailable` and the owner must try again. Sign-out does not yet end the session at OpenAI.

## Signing in

The exchange with OpenAI is built and tested. The program does not offer `sign-in` yet, because two parts are missing: the owner's Touch ID or password approval, and the local address that the browser returns to.

1. The guard makes the address for the browser, with the same fields as the Worker's today. It keeps the secret half (the PKCE verifier) to itself, so a code that another program sees is useless alone.
2. The browser's return must match the waiting sign-in exactly. A wrong call is ignored and does not end it. A sign-in works once, for five minutes, also when the clock is set back, and a newer one replaces it.
3. The guard exchanges the code and checks the returned identity: signature, issuer, client, nonce and times.
4. It saves the result. A failed sign-in leaves the earlier one as it was. A sign-out during a sign-in wins.

**The same account:** a second file, `chatgpt-account.json`, stays after a sign-out. It holds this installation's registration at OpenAI and a hash of the account, never its name or a token. Another account is refused. If this file is damaged, missing or does not match, the guard uses no sign-in, and a damaged one also stops new sign-ins.

**Another account** needs an administrator's approval. This part is a proposal and can still change. Root writes a small file that the guard only reads:

```json
{"version": 1, "purpose": "confluxor-chatgpt-account-change-v1", "installation": "urn:uuid:GUID", "id": "GUID", "issuedUnixMs": 0}
```

The file and its folder must belong to root, and nobody else may be able to write them. A shared folder such as `/tmp` is refused. The approval must name this installation and be less than 10 minutes old. It works once: the guard remembers the last used approval. The change ends all open calls, even when saving the new sign-in fails. No command writes this file yet, and the program does not read it yet.

## The ChatGPT check

Before the guard signs a proof, it will ask ChatGPT whether the kept sign-in can still use the model. This is the same question the Worker asks today: `GET https://api.openai.com/v1/models`, where the model must appear exactly once with `"visibility": "list"`. Only that answer counts as a yes. No request uses the check yet.

- **At most once in 15 seconds.** All waiting requests share one check. A caller that leaves does not stop it for the others. Within 15 seconds the last answer is used again, with its own time, so the later proof is shorter.
- **After failures it waits longer:** 15, 30, 60, 120 and 240 seconds, then 5 minutes. A success or a new sign-in ends the long wait.
- **An answer belongs to one sign-in.** It does not count after a sign-out or for a new sign-in.
- **A failed check keeps the sign-in.** It only means that no new proof can be signed.
- **No silent repeats:** .NET may send a request again by itself after a dropped connection. The guard allows one connection for each check and each renewal.

The guard uses ordinary certificate checks here. The Worker's optional settings for a pinned root certificate and revocation list (`CONFLUXOR_CHATGPT_OAUTH_*`) are not supported in the guard yet.

## Starting

`Confluxor.CredentialGuard serve SETTINGS` reads a JSON file with `version`, `ownerUserId`, `senderUserId`, `guardUserId`, `socketDirectory` and optionally `signInDirectory`. Without the last one, `token`, `status` and `sign-out` are `unavailable`. The guard refuses to start when:

- the settings are invalid, or accounts other than root and the guard can change them;
- it runs under another account than `guardUserId`, or the three accounts are not different, or one is root;
- .NET diagnostics are not switched off with `DOTNET_EnableDiagnostics=0`;
- another account can write to the socket's folder or a folder above it, or a link is in the path. A root-owned shared folder such as `/tmp` is accepted only above the socket's folder;
- another guard already uses the folder;
- the sign-in folder is not private, or another guard uses it.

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

They run offline as the current user with the real kernel identity. "OpenAI" is a TLS server on the same computer, and every credential is made up. They cannot use two accounts at once, so the full separation is still to be shown by the experiment and the installed checks.
