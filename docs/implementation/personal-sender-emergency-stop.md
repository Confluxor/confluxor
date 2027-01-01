# Emergency stop for the personal ChatGPT sender

Status: built and checked offline ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). The [setup](personal-sender-setup.md) can install the [sender](personal-sender.md) and the [guard](personal-credential-guard.md), but no package contains it yet. In a virtual Mac with macOS 27.3.1, `withdraw` also worked with the real accounts and services of that setup. A reactivation there, a real Mac and real Touch ID are still to be checked.

Use it when no more ChatGPT calls may leave this Mac, for example when a program or an account can no longer be trusted. An administrator stops the sender, and only an administrator can start it again. For an ordinary stop, the owner signs out of ChatGPT instead.

Never create or delete the file `withdrawn` by hand. Deleting it does not complete a reactivation, and creating it alone does not end an open call.

## Stop

```text
sudo Confluxor.CredentialGuard withdraw GUARD_SETTINGS SENDER_SETTINGS
```

The two files are the ones that the installer wrote for the guard and the sender. The command does all of this, also when one step fails:

1. It writes `withdrawn` in the sender's folder. From then on the sender refuses every call, also one that has started but has not used its permit yet.
2. It disables both services, so that macOS does not start them after a restart.
3. It ends the guard, which closes every open call, and then the sender.
4. It leaves a note in the guard's private folder. Whenever the guard starts, it first ends the ChatGPT sign-in on this Mac, and also tries to end the session at OpenAI.

It does not wait for another command before the first three steps. Then it waits up to 30 seconds for the lock below and repeats them, because a reactivation that was still working could have undone them.

It answers `Withdrawn.` and exit code 0 only when every step is done. Otherwise it names what is missing. Run it again. It is always safe to repeat, and also stops the services when the settings cannot be read.

## Start again

```text
sudo Confluxor.CredentialGuard reactivate GUARD_SETTINGS SENDER_SETTINGS
```

- It works at the earliest 15 minutes after the withdrawal was completed. No permit lasts longer, so none from before the stop is left.
- It refuses when the withdrawal is not complete, the guard runs, the clock was set back, nothing is withdrawn, or another command is still working.
- It starts the sender, removes `withdrawn` and starts the guard last. If a step fails, it switches both services off again, also for a restart. Run it again. If the guard may have started already, the 15 minutes start anew.
- A withdrawal that begins meanwhile wins, and the 15 minutes start anew. `withdrawn` and the note carry the same ID, so an interrupted withdrawal or a different file is never enough to start again.
- Afterwards the owner must sign in to ChatGPT and confirm again, with Touch ID or the password. Until then the guard gives no token and no proof, and no call can start.

`Reactivated.` means that macOS has loaded both services. It does not show that they keep running.

## What ends

| Authority | What ends it |
| --- | --- |
| Open calls | The guard's end closes the connection. The call stays recorded as uncertain and keeps its reservation, because OpenAI may have received it |
| Announced calls | The guard keeps them only in memory |
| Proofs | They last at most 60 seconds, and nothing signs new ones |
| Unused permits | The 15 minutes before a reactivation |
| The ChatGPT sign-in and the owner's confirmation | The note, at the guard's next start |

## Limits

- The session at OpenAI ends only when the guard starts again, and only if OpenAI answers within a few seconds. Without a connection it can stay open there, although this Mac no longer has the sign-in. To end it at once, the owner signs out before the stop, or ends the session on OpenAI's own page.
- Uncertain calls can be settled only after the reactivation, because the Host asks the sender for the outcome.
- It covers only the sender with its own account. In today's form the owner's account has the sender's folder, so every program of the owner could undo a stop.
- A reactivation can hang and go on later. If `withdraw` answered that it is not complete, always run it again: a withdrawal that could write neither the file nor the note leaves nothing that the reactivation could notice. If the reactivation had already finished its last check, it can still answer `Reactivated.` although both services are off.
- If a reactivation is killed with `SIGKILL` while `launchctl` runs, that `launchctl` does not hold the lock and may still finish. While `withdrawn` is there, the sender refuses every call. If the guard was already starting, `withdrawn` is gone and both services can run, as after a complete reactivation: no call can start until the owner has signed in and confirmed again. A `withdraw` that runs meanwhile can say `Withdrawn.` although macOS starts one of the services again after a restart. The sender still refuses every call, and running `withdraw` again switches both off.
- "Ended" means that macOS no longer has the service loaded. The command does not look for a program that somebody started in another way.
- Removing the installation also ends a withdrawal. A new installation has a new guard key and no sign-in. An installation that fails and undoes itself does not end a withdrawal.
- `withdraw-subscription-authority` in the Host is something else: it switches off the row in the database, and does not change.

## For the installer

- The services must be named `org.confluxor.credential-guard` and `org.confluxor.personal-sender`, with files of the same names in `/Library/LaunchDaemons`. `InstalledServices.cs` in the guard's source holds the names, the paths and the call to launchctl, and depends only on `PosixPrivateStorage.cs`, so that the installer can compile the same files.
- Every command that starts or stops the services takes the lock `/Library/Confluxor/chatgpt.lock` with `InstalledServices.TryLock`, before its first check and until it ends. The installer creates the folder, which only root may change, and never deletes the lock file. Only `withdraw` goes on without the lock, and then says that it is not complete.
- The refresh of the certificate lists, `org.confluxor.certificate-lists`, goes on after a withdrawal. It has no sign-in and sends no call, and the guard needs current lists to end the session at OpenAI.
- An update must keep `withdrawn` and the guard's note, and must not enable or start a disabled service.
- The guard's program must belong to root, because an administrator runs it. Every account must be able to read it.
- It should give the administrator a short command with the paths filled in.

## Checks

```bash
python3 -I -B tests/independent/emergency-stop/test_emergency_stop.py
```

40 checks, less than a minute. They run on macOS and Linux. Real: the files, the guard's sign-in and the lock on its folder. Stand-ins: macOS's service control and OpenAI. One account plays all of them.

```bash
python3 -I -B tests/independent/emergency-stop/test_stop_path.py --library BRIDGE --library-sha256 HEX --openssl OPENSSL --openssl-sha256 HEX
```

macOS only, about one minute. It withdraws during a real call through the guard, the sender and the native library, restarts, and reactivates. OpenAI and macOS's service control are stand-ins.

The first is registered as `v1-emergency-stop`. The second is a registered manual check, because it needs the exact built library.

**To check by hand on an isolated Mac with the three real accounts:** that the file and the note belong to the right accounts, that both services stay off after a real restart, that an ordinary user is refused, and the reactivation with real Touch ID.
