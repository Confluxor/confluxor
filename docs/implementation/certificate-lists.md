# Stored certificate revocation lists (Refs #55)

The library accepts a caller-supplied download function. Only the [credential guard](personal-credential-guard.md#known-limit-certificate-revocation) reads the stored lists, off by default. No runtime refreshes them yet.
It adds no network client, scheduler, trust anchor or change to connection policy.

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

## Known limit

The shared reader stops at the first readable list. If that list has expired,
it refuses the connection even if another address has a current list.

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
