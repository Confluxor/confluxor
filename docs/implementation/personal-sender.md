# Personal sender under its own account

Status: building blocks only ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). Only the [setup program](personal-sender-setup.md) writes the two files that switch them on, and no package contains it yet. Nothing asks the guard for proofs yet, and today's personal and managed senders work as before. The hidden accounts and the running sender were proven in a virtual Mac, without a ChatGPT call.

On a personal Mac, the sender will run under its own hidden account. The owner (with the Worker), the sender and the [guard](https://github.com/Confluxor/confluxor/issues/55) are then three different accounts.

## The installer's settings

The [installer](personal-sender-setup.md) writes one JSON file with exactly these fields. It holds nothing secret, so every account may read it.

| Field | Meaning |
| --- | --- |
| `version` | `1` |
| `purpose` | `"confluxor-personal-sender-service-v1"` |
| `deployment` | Installation ID |
| `profile` | Named profile, or `null` for the default installation |
| `ownerUserId`, `senderUserId`, `guardUserId` | Three different accounts. None may be root or a shared system account |
| `senderDirectory` | The sender's private folder. It does not need to be in the owner's home |
| `guardSocketDirectory` | The folder with the guard's private socket, `guard.sock` |

The file, its folder and every folder above must belong to root, and nobody else may be able to change the file or its folder. The path must be written in its plain form, without `//`, `.` or `..`. A shared folder such as `/tmp` is refused for the file, and so is a link. A missing or damaged file is an error. It never means "use the old rule".

`PersonalSenderInstallation.Allows` uses the new rule only when its caller passes these settings:

- The program runs as `senderUserId`, from `senderDirectory`, on macOS.
- The sender's own configuration names the same sender, owner, installation and profile, and requires the committed handoff.

Without the settings, the existing rules apply: one account in the owner's home for a personal sender, and separate accounts for a managed sender. A personal configuration with separate accounts is therefore refused until the settings exist. The saved form of today's configuration has not changed.

## Talking to the guard

`PersonalGuardClient` asks the guard for the access token (`token`) and for one call's connection (`connect`). The message format is the guard's.

- **The right guard:** before it sends anything, the sender asks the kernel which account opened the socket. It must be `guardUserId`.
- **The token** stays in memory. It is not printed or written.
- **The connection:** after a good answer to `connect`, the same socket leads to OpenAI. The client reads exactly the answer, so no byte of the call is lost.
- **Any other answer** ends the request with a fixed reason, such as `guard-busy`. The client never repeats a request and sends nothing to OpenAI itself, so a refused call was not sent.
- **Limits:** 20 seconds for `token`, because the guard may have to renew the sign-in, and 10 seconds for `connect`. A slow answer does not extend them. They use elapsed time, so setting the clock back has no effect. That counter stands still while the Mac sleeps, so whoever uses the client must still check the permit's deadline afterwards.

## Sending one call

`PersonalGuardedRoute` fixes the order. It works only when `DedicatedSubscriptionAuthority.Guarded` is set, which only the start command below does.

1. Read the proof from the request header `Confluxor-Sender-Proof`. Exactly one header with 1 to 4096 printable characters is accepted. Anything else is refused with 403 before the permit is read. The proof is then checked once, also when the permit is refused later, so the sender never forgets a newer proof or the time that has passed.
2. Check the permit, as today, with one difference: a call may last longer than its first proof, which the guard renews while the call runs. The proof must be current now. The permit must end before the owner's confirmation and the certificate do, and may last at most as long as the route allows.
3. Check the [withdrawal](personal-sender-emergency-stop.md), then the proof against the pinned trust. Its account, model, address, installation and profile must also be those of the sender's configuration.
4. Prepare this call's certificate lists, then ask the guard for the token. It must last until the permit's deadline.
5. Ask the guard for the connection, naming the dispatch and the hash of the exact permit bytes.
6. Pass the scheduler's check in the database, as today.
7. Use up the one-use permit. Immediately before this, the withdrawal, the proof and the deadline are checked again. The proof must also last 15 more seconds, or until the permit's deadline if that is sooner. Otherwise the start was too slow, and the reason is `proof-ends-soon`.
8. Send over the open connection.

**If a personal Build call ends anywhere from step 3 up to the one-use permit:** nothing was sent. This covers refusals, a withdrawal, the deadline, a database error and any other failure. The sender closes the connection, records the work permit as "not sent" with the existing fence, and logs only the dispatch and a fixed reason. As with today's refusals before a send, that work can never be sent later. A retry needs new work.

**After the permit is used up**, a failure stays uncertain, as today, and the call is never repeated.

**Time:** the proof and the deadline count both the clock and the running time. A clock set back, or a Mac that slept while the guard answered, therefore cannot stretch them.

**No saved token:** in this form the sender's configuration must not name a saved token, and `subscription.json` is not read. The guard has already checked the sign-in's client, account and scopes.

**The connection:** `HybridCurlTransport.HandlerOverConnection` lends the open socket to the native function `ox_curl_transfer_connected_v1`. The library works on its own copy and ends the connection before it returns. The sender then closes its socket as usual. One connection carries one request, also when a second one comes while the first is running. A library without that function is refused before a call. The library must be one that works on its own copy: an earlier test build closed the socket itself, under the same function name.

**A call that outlasts its first proof:** only the guard gets the renewals, which the Worker asks for. The sender does not get them and does not stop a running call when its first proof ends. The guard does that alone, by closing the connection when the call's last good proof expires. The Worker's part is not built yet.

### Refreshed certificate lists

Only the guarded sender accepts version 2 of the pinned `transport/selection.json`. It keeps `librarySha256` and `rootSha256` and replaces `revocationsSha256` with `revocationLists`, the plain absolute path of a folder. Version 1 still reads the pinned `revocations.pem` once. The [setup](personal-sender-setup.md#the-certificate-lists) writes version 2 and lets macOS refresh the folder.

Version 2 checks the selection at startup, so the sender can answer questions about earlier calls even with an empty folder. After accepting a proof and before asking for a token, it reads root-owned DER files named with 64 lowercase hex digits and `.crl`. Each file may hold up to 8 MiB. It keeps lists from `thisUpdate` inclusive to `nextUpdate` exclusive and gives that call up to 64 lists and 8 MiB of PEM. An unsafe or damaged file, an unreadable folder, an oversized bundle or no current list from the pinned root leaves the work recorded as “not sent”.

The HTTPS library verifies signatures and scope. If only the intermediate's list has expired or is missing, TLS refuses before sending any request. The permit has already been used, so the outcome stays uncertain. OpenAI may present a certificate whose list was never fetched. Calls then fail until a refresh supplies it. This route has never been tried against real OpenAI.

## The Worker's public route

The Worker runs as the owner and can no longer open the sender's folder. It reads one public file from the installer instead, under the same file rules as the settings above (at most 64 KiB). `PersonalSenderRoute` checks it.

| Field | Meaning |
| --- | --- |
| `version`, `purpose` | `1` and `"confluxor-personal-sender-route-v1"` |
| `installation` | Installation ID and profile |
| `authorityEpoch`, `port`, `qualifiedSince`, `listenerCertificate` | The receiver's database authority, local port, start time and self-signed `localhost` certificate |
| `sender` | The sender's exact configuration. It must not name a saved token |
| `proofKey`, `proofKeySha256` | The public key that signs the guard's proofs, and its pin |
| `guardSha256`, `senderSha256`, `tlsHelperSha256`, `networkLimitSha256` | The installed programs that every proof must name |
| `enrolledReceiverSettingsSha256`, `enrolledCertificateSha256` | The receiver settings and the listener certificate that the Worker was enrolled with. They stay the same when the certificate or a program is renewed |
| `handoffTokenSha256` | The hash of the Worker's own token for the sender. The installer makes the token from at least 256 random bits, so its hash may be public |

- **What is pinned:** the ChatGPT account, through its existing hash. No token or token hash is pinned, so a renewed token changes nothing.
- **What keeps the route's identity:** a new certificate, proof key or program keeps the identity that accepted Builds name. Another account, permit key, ledger, model, port or authority changes it.
- **What calls name:** `Qualification` is this lasting identity in capital letters, the same value as `routeSha256` in the proofs. The database therefore needs no change after a renewal. A permit also names the hash of the sender's exact configuration, so a permit from before a change of settings is still refused.
- **When it is current:** only while the latest general proof is. `PersonalProofSource` checks each proof, keeps the last good one, and counts its time with both the clock and the running time. The owner's confirmation bounds the route for 30 days, or the certificate if it ends sooner.
- **Sending:** `DedicatedSubscriptionHandoff` adds the current proof to the request. Without one, nothing leaves the Worker.

## Starting the sender

```text
provider-check-guarded-subscription SERVICE_FILE ROUTE_FILE RECEIVER_SETTINGS_SHA256 --transport-sha256 SELECTION_SHA256
provider-serve-guarded-subscription SERVICE_FILE ROUTE_FILE RECEIVER_SETTINGS_SHA256 --transport-sha256 SELECTION_SHA256
```

Both work only on macOS, with two files that root installed, as the account that they name. The sender's folder keeps today's file names, without `subscription.json` and the catalogue receipt. `configuration.json` must contain exactly the bytes that Confluxor writes for the route's `sender`. The start is refused when:

- the two files name different installations, accounts or folders;
- the hash of the Worker's token in the sender's folder differs from `handoffTokenSha256`;
- the TLS helper in the receiver's settings is not the one that the route and the proofs name;
- the receiver's settings differ from their pin, or name another port, authority, certificate or installation;
- the pinned HTTPS library cannot use an open connection.

The two installed files are read once. After replacing them, start the sender again. Results of earlier calls can be read without a proof.

After a power failure or a killed program, the sender's old socket is still in its private folder. This sender removes it at the next start, so that macOS can start the service again by itself. It first takes a lock on the folder, which lasts as long as the program runs, and then makes sure that nothing answers at the socket. A second sender, a socket that answers, or another kind of file with that name is still refused. The other senders are unchanged and refuse any old file.

The [setup](personal-sender-setup.md) starts this sender inside a network limit that also closes macOS's directory service. The program can therefore not ask which groups an account is in. In .NET, `File.GetAttributes` and `FileSystemInfo.Attributes` can ask that, and then fail. Code that this sender uses must look for links with `LinkTarget`, as `HybridCurlTransport.IsLink` does.

## Connecting the Worker

`CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_SENDER_ROUTE_FILE` names the installed route file. Without it, the Worker works exactly as before. With it:

- `CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256` stays required and must equal `enrolledReceiverSettingsSha256`. The old folder and predecessor settings must be absent.
- The file must belong to root and name this installation, this profile and the account that runs the Worker.
- The Mac Host also sets `CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_SENDER_SERVICE_FILE`. It names the sender's settings, `service.json` beside the route file, which hold the guard's socket folder and account. The Worker does not read it yet. The portal's sign-in (issue #45) and the code that asks the guard for proofs will. They must refuse a file that is missing or does not match the route. The Host never sets it together with the folder of a sender that keeps its own token.
- Only a Build pinned to the lasting route can use it.
- The Worker can start before the first proof, but no call can start.

The owner's [Host command](../deployment/personal-managed-engineering.md#enrol-the-worker-and-select-the-installed-sender) enrols the Worker's token once, with admission and dispatch closed. The Host checks the token hash before staging the credential through standard input. It publishes the inventory last and reuses it only for the same provider, model and binding. It then invokes the Worker with the following arguments.

```text
provider-enroll-personal-receiver --sender-route ROUTE_FILE ENROLLED_SETTINGS_SHA256 INVENTORY_SHA256 SELECTION_SHA256
```

This reads the route file and the owner's own files, never the sender's folder. It checks the token against `handoffTokenSha256` and needs no current proof, because it starts no call. The enrolment stays valid after a renewed certificate, a new program or new settings. The form without `--sender-route` works as before.

`PersonalCatalogueSelection.RenewProof` is where the code that asks the guard for proofs connects. **Nothing sets it yet, so this route refuses every call.**

Known limit: recovering an accepted author call reads the sender's permit ledger directly. The Worker cannot read the ledger of another account, so that recovery is refused for this route.

## Checks

```bash
dotnet run --project tests/independent/personal-sender/PersonalSenderChecks
```

Add `-- identity`, `-- guard`, `-- send`, `-- worker`, `-- start` or `-- launch` for one part. The last two need macOS. The checks run offline as the current user, with made-up values and a stand-in guard, scheduler and provider. The guard uses a real private socket. They cannot create a root-owned file or a second account. The checks are not yet in the registered test inventory, which needs owner approval.

### Refreshed list checks

Run `dotnet run --project tests/independent/personal-sender/SenderListChecks --disable-build-servers -p:UseSharedCompilation=false` and `python3 -I -B tests/independent/personal-sender/SenderListChecks/test_sender_lists.py --library BRIDGE --library-sha256 HEX --openssl OPENSSL --openssl-sha256 HEX`. The first suite needs `python3` and OpenSSL 3 or later on `PATH` to make disposable fixtures. The second needs the reviewed macOS bridge and uses a private socket.

On macOS, the issue #55 changes based on `86a954fffb6e4107cd014a23c12ea6d0f7eb8f39` passed 36 list checks, 10 native checks, 374 existing sender checks and 15 whole-path checks offline, with no failures or skips. All five deliberate faults were detected. The first suite is registered as `v1-055-sender-lists` for macOS on Apple Silicon. The second is a manual check. This does not prove a live call or account separation.

### The whole path

```bash
python3 -I -B tests/independent/personal-sender/WholePath/test_whole_path.py --library BRIDGE --library-sha256 HEX --openssl OPENSSL --openssl-sha256 HEX
```

macOS only, about 100 seconds. It runs one call through the owner's helper, the guard, the proof, the sender and the native library, with made-up credentials. OpenAI, its sign-in, Touch ID, the Secure Enclave and the browser are stand-ins on this computer. It also runs the important failures: no proof, an expired proof, a used permit, a wrong program hash, a sign-out, an administrator's stop, a killed guard, and a call of over 60 seconds with and without renewed proofs.

It has only one account, which plays the owner at one door of the guard and the sender at another. It therefore does **not** show that three real accounts keep each other out. Real Touch ID, the Secure Enclave, the browser, the scheduler's database, the TLS program in front of the receiver, the installer's root-owned files and the Worker's own renewal are also not part of it.

Two things that it showed, for whoever connects the Worker:

- After a new sign-in, `renew` can answer `unavailable` for up to 15 seconds. The guard asks ChatGPT at most that often. Ask again instead of reporting an error.
- When the sender's last proof has expired, it refuses a request with 403 and writes nothing in the ledger. The existing question for the outcome then settles the call as not sent.
