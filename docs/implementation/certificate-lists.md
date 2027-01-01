# Stored certificate revocation lists (Refs #55)

The library accepts a caller-supplied download function. The refresh command
uses it. The [setup](personal-sender-setup.md#the-certificate-lists) of the
personal ChatGPT sender runs the command regularly. The
[credential guard](personal-credential-guard.md#known-limit-certificate-revocation)
and the [sender](personal-sender.md#refreshed-certificate-lists) use the stored
lists to check connections, both only when their settings name the folder.

For each certificate below the root, refresh visits the HTTP addresses accepted
by the Worker's shared parser. It asks the shared verifier to check the signature,
issuer, dates and scope using an in-memory certificate with the same issuer name
and authority flag, a random serial and a throwaway signing key. This lets a
genuine list that revokes the presented certificate replace an earlier good list.
The connection callback checks the real certificate against the stored bytes.

A failed download returns `Unavailable`. A download that fails verification at
the current time returns `NotUsable`. A storage failure returns `NotSaved`.
Each leaves the stored file in place and refresh continues to the next address.
Caller cancellation stops the run.

Identical verified bytes return `Unchanged`. For comparison only, refresh checks
the stored list at its own issue time (`thisUpdate`), including its signature,
issuer and scope. A later verified issue time on disk gives `OlderRefused` even
after expiry or a clock setback. A newer current list can replace an expired
one. Damaged files and lists signed by another key count as missing. An equal
date with different valid bytes permits replacement.

Use one writer and a pre-existing absolute directory without group or other
write access. Folder ownership checks come later. Each filename is the lowercase
SHA-256 hex digest of the UTF-8 absolute URI followed by `.crl`. Each save
deletes any leftover `HASH.crl.new` for that address, creates it with
`FileMode.CreateNew`, flushes it to disk at mode 0644 and atomically renames
it over `HASH.crl` in the same directory.
Reads reject links, missing or empty files and files over 8 MiB.
On macOS and Linux, reads use a read-only descriptor without taking a file
lock, so another reader's lock cannot hide a newer list during rollback checks.

## Refresh command

`confluxor-certificate-lists` takes one argument, the absolute path of the
existing store. It refuses a linked `refresh.lock` and holds that file open
exclusively for the run. New lock files use owner-only mode 0600 and stay
in place after the handle closes.

The command contacts `auth.openai.com` then `api.openai.com` directly on TCP
port 443. Each TLS 1.2 or 1.3 handshake must pass system trust, hostname,
validity and server authentication checks. Certificate downloads are disabled.
Only this discovery handshake omits revocation checking because it obtains
the chain needed to find the lists. It sends no application data. The command
copies the chain, closes the connection and uses the shared HTTP downloader
for the list addresses. Each list still needs its issuer's signature.

The connection and handshake share 15 seconds. Each download gets 30 seconds,
within a three-minute total. The command reads the clock once per host for
list verification. It makes no retries. A download timeout gives `Unavailable`.
Each result line gives the host, outcome and list URI. A host without lists
prints `NoLists`. A connection or certificate parsing failure prints `Failed`.
The next host still runs if time remains.

| Exit | Meaning |
| --- | --- |
| 0 | Both hosts supplied lists and every result was `Saved` or `Unchanged`. |
| 1 | The run timed out or a host or list failed. Successful saves remain. |
| 2 | Invalid arguments, unsafe folder or unusable lock. No connection. |
| 3 | Another run holds the lock. No connection. |

## Known limits

The shared reader stops at the first readable list. If that list has expired,
it refuses the connection even if another address has a current list.

The command does not check who owns the folder and its parents. The setup
gives them to root, and the sender accepts only root's lists.
OpenAI may present a different certificate later or to a different TLS client.
If it names an unfetched list, the guard must refuse the connection until a
refresh obtains it. The connected guard does refuse it. The command has
never run against the real addresses.

## Local verification

Checks ran on macOS only, with local changes based on
`29faac66f3763e576b8879f905f3a1eb9c82262b`. The original 43 synthetic checks
and 63 separate OAuth revocation checks passed before these fixes. The shared
verifier did not change again, so the OAuth suite was not repeated.

Four new checks failed before their respective fixes. Reverting the stored
time comparison reproduced both rollback failures. After restoration and all
fixes, `without-platform` passed 42 checks and skipped five. The full offline
run passed all 47, including the five macOS chain callbacks, with no failures
or skips. Live use remains untested.

### Refresh checks

On macOS only, with local changes based on
`77f0aa834c35830de1559fbf9bd5d0ca1b9f0a76`, the original 31 checks in
`tests/independent/crypto/CertificateListRefresh` failed against empty methods.
After implementation, `without-platform` passed 22 and skipped nine. The full
run passed all 31 with no skips, including nine loopback checks with synthetic
certificates and in-memory lists. The checks caught acceptance of a wrong
hostname, missing locking, stopping after the first failure and treating
`NotUsable` as success. After restoration the 22 sandbox checks passed again.

Three additional checks failed before the locking fixes. Restoring the old
read method reproduced both locked-list failures. With the fixes restored,
`without-platform` passed 25 and skipped nine. The full macOS runs passed
all 34 refresh checks and all 47 checks in
`tests/independent/crypto/CertificateLists`, with no failures or skips.

On Linux, the first version passed 32 of 34 refresh checks because the test
server treated a connection reset as a failure. The server now accepts a
reset only when no byte arrived after the handshake. Two added reset checks
bring the total to 36, of which `without-platform` passes 25 and skips 11. On
macOS all 36 pass, and sending one byte from the command failed both checks
that forbid it. At `450d092a53577b9496f08ce06fa78adf8e9474ed` all 36 refresh
checks and all 47 store checks also pass on Linux, on x86_64 and on ARM64.

### Registered checks

After the merge with `dev` at `a2cbe442d0477f0d06cbf21971901760a5374eb5`,
these ran on macOS 27 with Apple Silicon and passed with no failures or skips:

```bash
python3 -I -B scripts/v1_additive.py v1-055-certificate-lists
python3 -I -B scripts/v1_additive.py v1-055-certificate-list-refresh
CONFLUXOR_ENGINEERING_CUSTODY=<private folder> python3 -I -B scripts/v1_additive.py v1-005-oauth-revocation-lists
```

They passed 47, 36 and 63 checks. The checks on a pull request do not run
these three suites, so a green pull request says nothing about them.
