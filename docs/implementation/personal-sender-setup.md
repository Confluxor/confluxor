# Setup of the personal ChatGPT guard and sender

Status: parts 1 and 2 of 4 are built ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). No package contains the setup yet. After part 2 the [guard](personal-credential-guard.md) and the [sender](personal-sender.md) run, but the Worker and the database are not connected, so no ChatGPT call is possible.

- **Part 1** passed all 16 checks as an administrator in a virtual Mac with macOS 27.3.1 on 30 and 31 December 2026: real accounts and services, 80 setups and removals killed at different moments, two real restarts, and a withdrawal by the emergency stop. It has never run on a real Mac.
- **Part 2** passed as an administrator in the same virtual Mac on 31 December 2026, with stand-ins for OpenAI, the browser and Touch ID: the sign-in, the confirmation, `finish`, the running sender, its start after a kill and after a hard power-off, the sign-out, the emergency stop, a hostile program with the sender's account that puts links in the place of its files, and `finish` killed at 25 different moments. Removals stop there while nobody answers [macOS's question](../troubleshooting.md#the-chatgpt-removal-does-not-continue), and work when they are repeated. It has never run on a real Mac.
- **A real sign-in is not possible yet**, because the guard still refuses the real OpenAI, see [known limit](personal-credential-guard.md#known-limit-certificate-revocation).

| Part | What it adds |
| --- | --- |
| 1. Setup core | Two hidden accounts, the folders, the settings, the guard's service, and a complete removal |
| 2. First sign-in | The owner's commands, the check of the guard's proof, the route file, the sender's files and its service |
| 3. Host | The database row and the Worker's settings |
| 4. Package | The programs in the Mac package, and short commands |

The code is in `src/Confluxor.SenderSetup`. It is a small program of its own, because it runs as root. It loads neither the Worker nor the guard. It compiles small existing files that depend on nothing else: the private file checks, the names of the two services, the format of the proof, the guard's measuring of files, and the kernel's answer about who is behind a socket.

## Commands

```text
sudo sender-setup install --deployment GUID --profile NAME --provider ID --model NAME --approval-key KEY --sender-port PORT --database-port PORT
sender-setup sign-in --key FILE
sender-setup confirm --key FILE
sudo sender-setup finish --database-ca FILE
sender-setup sign-out
sudo sender-setup uninstall [--session-stays-open]
sender-setup status
```

The order is `install`, `sign-in`, `confirm`, `finish`.

- The owner is the personal account that runs `sudo`.
- `--approval-key` is the public key that the [owner's helper](personal-owner-approval-v1.md) prints.
- `--provider` and `--model` allow only what the [signed proof](personal-sender-proof-v1.md) can name: up to 128 letters, digits and `-._:/`.
- `--key` is the owner's private key file, which the same helper made. It must be named `chatgpt-approval-key` and be in a folder that belongs to the owner and has mode 700.
- `--database-ca` is the certificate that signed the certificate of the local database, `postgres-ca.pem` in the owner's profile. Only the certificate itself is copied.
- `status` changes nothing and needs no administrator.

## What an installation makes

| Place | Owner, mode | Content |
| --- | --- | --- |
| `/Library/Confluxor/chatgpt-setup.json` | root, 644 | The record of this setup: its ID, its accounts and its state. Nothing secret |
| `/Library/Confluxor/ChatGPT/programs` | root, 755 | Copies of the guard, the sender, the TLS helper and the helper that asks the owner with Touch ID. An update of the app does not change them |
| `…/settings` | root, 755 | `guard.json`, `service.json` and `sender.sb`, the sender's network limit. After `finish` also `route.json`, the [public route](personal-sender.md#the-workers-public-route) |
| `…/lists` | root, 755 | Empty. Reserved for the certificate lists |
| `…/logs` with `guard.log`, after `finish` also `sender.log` | root, 755; the files: guard or sender, 600 | The error text of the two programs. macOS opens these files for them, so they must not be able to put a link in their place |
| `…/guard` with `sign-in`, `proof-key`, `tmp` | guard, 700 | The guard's private files |
| `…/guard-exit` | guard, 755 | The guard's socket. Every account may connect, and the kernel names the caller |
| `…/sender` with `socket`, `tmp` | sender, 700 | The sender's private files. After `finish` they include its keys, its certificate for `localhost`, the database password and, in `transport`, the HTTPS library with OpenAI's root certificate and the revocation list |
| `…/handover` with `handoff-token` | root, 700; the file: 600 | Only after `finish`: the token that part 3 gives to the Worker |
| `…/sender-ledger` | sender, 700 | The used permits. The sender refuses to start when this folder is inside its own |
| `/Library/LaunchDaemons/org.confluxor.credential-guard.plist` | root, 644 | The guard's service |
| `/Library/LaunchDaemons/org.confluxor.personal-sender.plist` | root, 644 | Only after `finish`: the sender's service, inside its network limit |

The accounts are `_confluxorguard` and `_confluxorsender`, each with its own group. They have no password, no shell and no home folder, and are hidden. They get the two highest free numbers from 450 to 499. Their `RealName` is `Confluxor ChatGPT` and the setup's ID. This mark is the first value that the setup writes.

`guard.json` names a route of 64 zeros. No real route has this hash, so the guard can sign in, but no call can use its proofs. `finish` writes the real one.

## The first sign-in

The owner's commands run without `sudo`. They ask the guard and start the owner's helper. They never see a password or a token.

1. **`sign-in`** opens a request at the guard. The owner approves it with Touch ID, and then signs in to ChatGPT in the browser. The command waits and says how it ended.
2. **`confirm`** asks the owner to confirm, again with Touch ID, that ChatGPT's own settings have a limit for Confluxor and that extra credits are off. The confirmation is good for 30 days.
3. **`finish`** does the rest as the administrator, in this order:
   1. It refuses after an emergency stop, when a service is switched off, when the package has no HTTPS library or certificate lists (`package/transport` with `bridge.dylib`, `root.der` and `revocations.pem`), when the network limit was changed, or when the sender's port is used.
   2. **It tries the network limit** as the sender's account. macOS itself must refuse the internet and another port of this Mac, both over IPv4 and IPv6, UDP to the internet and on this Mac, another private socket, listening elsewhere, and another program. The guard must be reachable. Only macOS's own refusal counts, so a missing network does not look like a working limit. This shows that the limit is active and closes these ways. It is no proof that nothing else is open: the rules for system services, service jobs and Apple events are installed and compared, but not tried. The rules are the installed ones and one more line, which lets the setup's own program start.
   3. **It gets a fresh proof** from the guard, as the owner, and checks all of it: the signature with the guard's installed key, the time, this installation, profile, model and address, and the hashes of the guard, the sender, the TLS helper and the network limit, which the setup measures itself. The proof also tells which ChatGPT account signed in.
   4. It writes the sender's files and `route.json`. The setup makes new keys, a certificate for one year, the database password and the Worker's token. Root makes the files in a folder that only root can enter, gives them to the sender's account there, and then moves them. The sender could put a link in the place of anything in its own folder, so root writes, gives away and deletes nothing there through a path. Old files are deleted with the sender's own rights.
   5. It gives the guard the real route, starts it again, and checks a second proof for exactly this route and the same account.
   6. The sender checks its own files, as its own account and inside the limit.
   7. **The sender starts last.** The setup waits until its port answers.

If a step of `finish` fails, it removes the sender's files and service again. The guard then runs as before, and the sign-in stays. After a sudden stop, `status` says so, and `finish` can simply be run again. It never removes the mark of an emergency stop and never switches a service on again.

What part 3 still has to do: give the database password to the database, enrol the Worker with the token, and then delete the `handover` folder. Until then the sender refuses every call.

`sign-out` ends the session at OpenAI and deletes it here. If OpenAI does not confirm it, the command says that you should also disconnect Confluxor in ChatGPT's settings.

## What the setup refuses

`install` checks all of this before it changes anything:

- root through `sudo`, Apple Silicon, macOS 27, and the values above;
- a complete package without links, which only root can change, down to each file and its access list;
- no earlier setup, and no account, service or folder with one of its names;
- neither service switched off. After an old stop, `sudo launchctl enable system/NAME` lifts it;
- a free port for the sender, and no earlier ChatGPT sender in the same profile.

A refusal can leave only the empty lock file, see below.

macOS 27 is the only version on which the network limit was tested. Another version needs a new test and then a change to the list in the code.

## One command at a time

`install`, `finish` and `uninstall` hold the lock `/Library/Confluxor/chatgpt.lock` while they check and change the installation, and refuse at once while another command holds it. The emergency stop's commands use the same lock. macOS frees it when the program ends, also after a crash. Only root can open the file, so nobody else can block a command. The file always stays, also after a removal: a program that still had a deleted file open would not keep out one that makes a new file.

## When something goes wrong

The record is written before anything else is made, and removed last.

- **A step fails:** the setup undoes itself and says why.
- **The Mac or the program stops suddenly:** the record stays. `status` says that the setup did not finish, `install` refuses, and `uninstall` removes what is there. An account that macOS had only begun to make has no mark yet. It is removed too, when it has neither a mark nor a number, because the name was free before.
- **`finish` fails or stops:** see [above](#the-first-sign-in). `uninstall` works from there too.
- **The removal stops:** run `uninstall` again. Every step may already be done.

## Removal

`uninstall` stops the services, ends the accounts' programs, and removes the folders, then the accounts, and last the record.

**macOS may ask** whether Terminal may "administer your computer" while an account is deleted. Choose **Allow**. It can ask again at the next removal, because the answer does not last. The setup waits up to two minutes for it. If the removal stops there, run it again. What happens after "Don't Allow" was not tried.

- It refuses while ChatGPT is signed in, because only the guard can end the session at OpenAI. It looks again when the guard has stopped, and if a sign-in has just finished, it tries to start the guard again and says so when macOS refuses. Run `sender-setup sign-out` first, after a restart of the Mac if the guard does not run. If that is not possible, for example after an emergency stop, disconnect Confluxor in ChatGPT's settings and use `uninstall --session-stays-open`.
- An emergency stop always leaves a note about signing out, also when nobody ever signed in. Then the removal says that no session can be open, and asks only for `--session-stays-open`.
- If ChatGPT was ever signed in here, it asks you to check ChatGPT's settings. A sign-out may not have reached OpenAI.
- It stops at an account or group that has our name but not this setup's mark. It also stops when our account has another number, or when another account has the same number, because programs and folders are found by that number.
- **The ledger of used permits is kept** when it is not empty, in `/Library/Confluxor/kept-ledger-ID/ledger`. Only root can enter that folder. The files themselves are not changed and still name the removed account's number. The ledger shows which permits were used, and a call may still be uncertain.
- macOS makes a few folders for every account in `/private/var/folders`, and protects some of them even from root. When some stay, the removal names the account. They can stay.
- When an administrator had switched a service off, for example with the emergency stop, the removal ends that and says so. A new setup has a new guard key and no sign-in. A setup that undoes itself does not end such a stop.

## Limits

- An update of the programs or the settings, and another ChatGPT account, are not supported. Remove the setup and install again.
- The sender's certificate ends after one year, and the revocation list much earlier. Renewing them is not built yet.
- One setup for each Mac, for one owner.
- The setup trusts root. Another administrator who changes these files or accounts at the same time is not held back by the lock.
- Time Machine is told to leave the folder out. If it refuses, the setup goes on and says so. Never restore this folder from a backup: an old ledger or an old proof counter would forget what was used.
- The network limit has one known gap. macOS's certificate service may fetch certificate data from the internet for the sender.
- The network limit opens UDP port 42 on this Mac for the sender. .NET's TLS on macOS makes a UDP connection to `127.0.0.1:42` before it begins, only because macOS wants an address there, and sends nothing over it ([.NET's source](https://github.com/dotnet/runtime/blob/v10.0.11/src/native/libs/System.Security.Cryptography.Native.Apple/pal_networkframework.m)). Without it the sender cannot reach the database, which needs TLS 1.3. No other UDP port and no address outside this Mac is opened. The rule holds for the sender and its TLS helper, and macOS enforces it: the sender's service runs inside `sender.sb`, which only root can change. `finish` compares that file with the setup's own rules, and each proof of the guard names its hash. If another program on this Mac listened at that port, a sender that was taken over could send it data.
- The guard cannot connect to the real OpenAI yet, see [known limit](personal-credential-guard.md#known-limit-certificate-revocation).

## Checks

```bash
python3 -I -B tests/independent/sender-setup/test_sender_setup.py
python3 -I -B tests/independent/sender-setup/test_owner_commands.py
python3 -I -B tests/independent/sender-setup/test_sender_settings.py
```

The first takes about three minutes, and the third about one. It lets every step of the setup, the finish and the removal fail once, and stops suddenly at every step. A step is a macOS command or one change of a file or folder. The sudden stops are before and after each command, between making an account and writing its mark, before each change of a file or folder, and between the two parts of a change that has two. They are not in the middle of deleting a folder with many files. A sudden stop is simulated in the program, so what a real power failure does to the disk is not shown. Afterwards nothing may be left, except the lock file, a used ledger, and macOS's own folders when the administrator is told about them.

macOS's account, service and process tools are stand-ins, and the current user plays root. On macOS the check compares the answers that the setup reads from `dscl`, `launchctl`, `ps`, `uname` and `sw_vers` with the real tools, with commands that only read. The commands that change something cannot be compared this way. On macOS the guard is real and starts with the written settings, except for two account numbers and without launchd, and a small probe tries macOS's real network limit. The setup's own trial of the limit runs too, and must notice ten kinds of holes. A hostile sender is simulated too, which puts links in the place of its files before every step of `finish`, and so are pipes and devices in the place of files that root reads.

The second runs the owner's commands against the guard's real parts, with stand-ins for OpenAI, the browser and the helper. The setup's proof is the guard's real one there.

The third builds the Worker. The sender's and the Worker's own code must accept every file that `finish` writes and calculate the same route, and must refuse them when one value differs. On macOS it also reads a pinned file inside the network limit that the setup writes, and opens the sender's TLS connection to a stand-in for the database there. That connection must fail without the rule for UDP port 42, and the addresses beside that port must stay closed. With `CONFLUXOR_HTTPS_LIBRARY` it also runs the sender's whole check command with the real HTTPS library.

They do **not** show that real accounts, real services, a real restart or the macOS commands that change something behave like the stand-ins. The virtual Mac showed it for both parts. Real Touch ID, a real sign-in, a real ChatGPT call and a real Mac are still open. All three are registered: `v1-owner-commands` for macOS and Linux, `v1-sender-setup` and `v1-sender-settings` for macOS on Apple Silicon. The run with `CONFLUXOR_HTTPS_LIBRARY` is manual.
