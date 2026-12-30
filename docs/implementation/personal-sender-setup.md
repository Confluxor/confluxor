# Setup of the personal ChatGPT guard and sender

Status: part 1 of 4, built and checked offline ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). **It has never run as an administrator on a real Mac**, and no package contains it yet. It installs and starts the [guard](personal-credential-guard.md) and prepares the [sender](personal-sender.md), but does not start the sender. So no ChatGPT call is possible after it.

| Part | What it adds |
| --- | --- |
| **1. Setup core (this page)** | Two hidden accounts, the folders, the settings, the guard's service, and a complete removal |
| 2. First sign-in | The account's hash, the route file, the certificate files and the sender's service |
| 3. Host | The database row and the Worker's settings |
| 4. Package | The programs in the Mac package, and short commands |

The code is in `src/Confluxor.SenderSetup`. It is a small program of its own, because it runs as root. It loads neither the Worker nor the guard. It compiles the existing private file checks and the names of the two services.

## Commands

```text
sudo sender-setup install --deployment GUID --profile NAME --provider ID --model NAME --approval-key KEY --sender-port PORT --database-port PORT
sudo sender-setup uninstall
sender-setup status
```

- The owner is the personal account that runs `sudo`.
- `--approval-key` is the public key that the [owner's helper](personal-owner-approval-v1.md) prints.
- `--provider` and `--model` allow only what the [signed proof](personal-sender-proof-v1.md) can name: up to 128 letters, digits and `-._:/`.
- `status` changes nothing and needs no administrator.

## What an installation makes

| Place | Owner, mode | Content |
| --- | --- | --- |
| `/Library/Confluxor/chatgpt-setup.json` | root, 644 | The record of this setup: its ID, its accounts and its state. Nothing secret |
| `/Library/Confluxor/ChatGPT/programs` | root, 755 | Copies of the guard, the sender and the TLS helper. An update of the app does not change them |
| `…/settings` | root, 755 | `guard.json`, `service.json` and `sender.sb`, the sender's network limit |
| `…/lists` | root, 755 | Empty. Reserved for the certificate lists |
| `…/logs` with `guard.log` | root, 755; the file: guard, 600 | The guard's error text. macOS opens this file for the guard, so the guard must not be able to put a link in its place |
| `…/guard` with `sign-in`, `proof-key`, `tmp` | guard, 700 | The guard's private files |
| `…/guard-exit` | guard, 755 | The guard's socket. Every account may connect, and the kernel names the caller |
| `…/sender` with `socket`, `tmp` | sender, 700 | The sender's private files |
| `…/sender-ledger` | sender, 700 | The used permits. The sender refuses to start when this folder is inside its own |
| `/Library/LaunchDaemons/org.confluxor.credential-guard.plist` | root, 644 | The guard's service |

The accounts are `_confluxorguard` and `_confluxorsender`, each with its own group. They have no password, no shell and no home folder, and are hidden. They get the two highest free numbers from 450 to 499. Their `RealName` is `Confluxor ChatGPT` and the setup's ID. This mark is the first value that the setup writes.

`guard.json` names a route of 64 zeros. No real route has this hash, so the guard can sign in, but no call can use its proofs. Part 2 writes the real one.

## What it refuses

It checks all of this before it changes anything:

- root through `sudo`, Apple Silicon, macOS 27, and the values above;
- a complete package without links, which only root can change, down to each file and its access list;
- no earlier setup, and no account, service or folder with one of its names;
- neither service switched off. After an old stop, `sudo launchctl enable system/NAME` lifts it;
- a free port for the sender, and no earlier ChatGPT sender in the same profile.

A refusal can leave only the empty lock file, see below.

macOS 27 is the only version on which the network limit was tested. Another version needs a new test and then a change to the list in the code.

## One command at a time

`install` and `uninstall` hold the lock `/Library/Confluxor/chatgpt.lock` while they check and change the installation, and refuse at once while another command holds it. The emergency stop's commands use the same lock. macOS frees it when the program ends, also after a crash. Only root can open the file, so nobody else can block a command. The file always stays, also after a removal: a program that still had a deleted file open would not keep out one that makes a new file.

## When something goes wrong

The record is written before anything else is made, and removed last.

- **A step fails:** the setup undoes itself and says why.
- **The Mac or the program stops suddenly:** the record stays. `status` says that the setup did not finish, `install` refuses, and `uninstall` removes what is there. An account that macOS had only begun to make has no mark yet. It is removed too, when it has neither a mark nor a number, because the name was free before.
- **The removal stops:** run `uninstall` again. Every step may already be done.

## Removal

`uninstall` stops the services, ends the accounts' programs, and removes the folders, then the accounts, and last the record.

- It refuses while ChatGPT is signed in, because only the guard can end the session at OpenAI. It looks again when the guard has stopped, and if a sign-in has just finished, it tries to start the guard again and says so when macOS refuses. Sign out first, after a restart of the Mac if the guard does not run. If that is not possible, for example after an emergency stop, disconnect Confluxor in ChatGPT's settings and use `uninstall --session-stays-open`.
- If ChatGPT was ever signed in here, it asks you to check ChatGPT's settings. A sign-out may not have reached OpenAI.
- It stops at an account or group that has our name but not this setup's mark. It also stops when our account has another number, or when another account has the same number, because programs and folders are found by that number.
- **The ledger of used permits is kept** when it is not empty, in `/Library/Confluxor/kept-ledger-ID/ledger`. Only root can enter that folder. The files themselves are not changed and still name the removed account's number. The ledger shows which permits were used, and a call may still be uncertain.
- macOS makes a few folders for every account in `/private/var/folders`, and protects some of them even from root. When some stay, the removal names the account. They can stay.
- When an administrator had switched a service off, for example with the emergency stop, the removal ends that and says so. A new setup has a new guard key and no sign-in. A setup that undoes itself does not end such a stop.

## Limits

- An update of the programs or the settings is not supported. Remove the setup and install again.
- One setup for each Mac, for one owner.
- The setup trusts root. Another administrator who changes these files or accounts at the same time is not held back by the lock.
- Time Machine is told to leave the folder out. If it refuses, the setup goes on and says so. Never restore this folder from a backup: an old ledger or an old proof counter would forget what was used.
- The network limit has one known gap. macOS's certificate service may fetch certificate data from the internet for the sender.
- The guard cannot connect to the real OpenAI yet, see [known limit](personal-credential-guard.md#known-limit-certificate-revocation).

## Checks

```bash
python3 -I -B tests/independent/sender-setup/test_sender_setup.py
python3 -I -B tests/independent/sender-setup/test_sender_settings.py
```

The first takes one to two minutes. It lets every step fail once, and stops suddenly at every step. A step is a macOS command or one change of a file or folder. The sudden stops are before and after each command, between making an account and writing its mark, before each change of a file or folder, and between the two parts of a change that has two. They are not in the middle of deleting a folder with many files. A sudden stop is simulated in the program, so what a real power failure does to the disk is not shown. Afterwards nothing may be left, except the lock file, a used ledger, and macOS's own folders when the administrator is told about them.

macOS's account, service and process tools are stand-ins, and the current user plays root. On macOS the check compares the answers that the setup reads from `dscl`, `launchctl`, `ps`, `uname` and `sw_vers` with the real tools, with commands that only read. The commands that change something cannot be compared this way. On macOS the guard is real and starts with the written settings, except for two account numbers and without launchd, and a small probe tries macOS's real network limit. The second builds the Worker and shows that the sender's own code accepts `service.json`.

They do **not** show that real accounts, real services, a real restart or the macOS commands that change something behave like the stand-ins. That needs an isolated test Mac. Neither check is in the registered verification yet.
