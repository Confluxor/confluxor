# Owner approval for ChatGPT, version 1

Status: built and tested offline ([issue #55](https://github.com/Confluxor/confluxor/issues/55)). The guard accepts these approvals, but nothing installs the guard or the new key yet. The real prompt was tried by hand on one Mac with a temporary test key, not together with the real guard.

The **guard** asks, the **helper** (`local-identity-signer`) shows the owner a macOS prompt for Touch ID or their password, and the guard checks the signed answer. There are two approvals:

| `approval` | What the owner approves | When |
| --- | --- | --- |
| `sign-in` | Starting a ChatGPT sign-in | Every new sign-in |
| `confirm` | The ChatGPT app limit is 10% and credits are off | After a new sign-in, and again before 30 days end |

## Challenge

The guard writes the challenge: UTF-8 JSON without spaces, at most 1,024 bytes, with every field present, in this order:

| Field | Value |
| --- | --- |
| `version` | `1` |
| `purpose` | `"confluxor-chatgpt-owner-approval-v1"` |
| `approval` | `"sign-in"` or `"confirm"` |
| `installation` | Installation ID, a lowercase GUID with hyphens, never all zero. The same value as `deployment` in the [sender proof](personal-sender-proof-v1.md) |
| `account` | The account hash that the guard keeps: SHA-256 as 64 uppercase hex characters. `null` only for a `sign-in` before any account is known. Never `null` for `confirm` |
| `email` | `null` for `sign-in`. For `confirm`, the email of the ChatGPT account that signed in: 1 to 254 printable ASCII characters, without space, `"` or `\` |
| `text` | `1`, the version of the prompt texts below |
| `nonce` | 32 random bytes as 43 characters of base64url without padding |
| `issuedUnixMs` | The guard's time |
| `expiresUnixMs` | At most 120,000 ms after `issuedUnixMs` |

Times are whole milliseconds since 1970 in UTC, from 1 to 253402300799999.

Every character is written as itself, never as a `\u` escape. The helper writes the challenge again from its values and refuses any difference. .NET's default JSON writer turns `+` into `\u002B`, and emails often contain `+`, so the guard must use `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`.

If OpenAI returns no verified email, the guard already refuses the sign-in. An account that cannot be confirmed therefore never replaces a working one.

## Signed approval

| Field | Value |
| --- | --- |
| `version` | `1` |
| `algorithm` | `"ES256"` |
| `payload` | Base64 of the exact challenge bytes |
| `signature` | Base64 of the 64-byte signature (`r` then `s`, IEEE P1363) over those bytes, ECDSA P-256 with SHA-256 |

It has the same shape as the sender proof, but another key and another `purpose`. [example-v1.json](../../tests/independent/owner-approval/example-v1.json) holds one signed approval of each kind with the public key. The test key that made them was thrown away.

## Prompt texts, version 1

macOS puts the program's name and "is trying to" in front.

- `sign-in`: "start a new ChatGPT sign-in for Confluxor. After you approve, the OpenAI page opens in your browser"
- `confirm`: "record that you checked your ChatGPT settings: the app limit for Confluxor is 10% and using credits is off. ChatGPT account: EMAIL"

The email comes last, so a long one cannot push the rest out of view. It is shown so that the owner notices a wrong account, not because it is secret.

A changed meaning needs a new `text` number. The helper refuses a number that it does not know, so the owner never approves a text that they did not see.

## Messages to the guard

They use the guard's normal framing and come from the owner's account, one request for each connection.

| Operation | `details` | Answer |
| --- | --- | --- |
| `challenge` | `{"approval": "sign-in", "operation": "GUID"}` | `{"payload": "BASE64"}` |
| `approve` | The signed approval | `sign-in`: `{"link": "https://..."}`. `confirm`: no details |
| `decline` | `{"nonce": "NONCE"}` | No details. The owner refused, or the prompt failed |

`operation` is the operation ID of the portal's `sign-in` or `confirm` request. The guard ties the nonce to it.

## What the guard must check

1. The signature, with the public key pinned at installation in a file that the owner's account cannot change.
2. The payload is byte for byte the one waiting challenge. This covers the installation, account, email, approval, text and times.
3. The challenge is unused. Remove it from the waiting list **before** acting, so that two answers at the same moment cannot both count. Keep it only in memory, so a restart forgets it.
4. It has not expired, by the clock **and** by a running-time counter. Refuse a time before `issuedUnixMs` too.
5. The account is still the same, and no sign-out or other sign-in happened since the challenge.

A new sign-in must not be usable before the owner's `confirm` for exactly that sign-in.

For `confirm`, save `issuedUnixMs` as `ownerConfirmedUnixMs`. It is never later than the real approval. If the clock is later found to be before that time, ask the owner again.

## The link and the browser's return

1. The helper finds the guard through the guard's settings file. That file and every folder above it must belong to root, on an APFS volume that keeps owners, and the file may have only one name (no hard link). Its numbers must be whole numbers, not `true` or `1.0`, and the owner's account must be able to read it. It uses `version`, `ownerUserId`, `guardUserId` and `socketDirectory` and ignores other fields. The helper asks the kernel which account is behind the socket, and it must be the guard's. Another program of the owner therefore cannot pose as the guard.
2. **The guard opens the return address first**, on `127.0.0.1` with a port that it chooses, and then sends the link. The browser returns directly to the guard. The helper, the Worker and the portal never see the returned code.
3. The helper accepts only a link to `https://auth.openai.com/api/accounts/authorize` that returns to `http://127.0.0.1:PORT/auth/callback`. Each parameter name has only `a-z` and `_`, and appears once. Each value has only `A-Z a-z 0-9 - . _ ~` and `%XX` escapes with capital letters, as .NET's `Uri.EscapeDataString` writes them. The port has no sign and no zero in front.
4. The helper hands it to macOS inside its own process, which passes it to the owner's default browser. It starts no other program, so the link is not in any program's arguments. The helper never prints it or writes it to a file. The Worker and the portal are not given the link or the account's email. They only learn whether it worked.

What this does not prevent: a hostile program in the owner's account could still get the link and the email. The browser keeps the link in its history, and a program that the owner made their default browser receives it. The link alone cannot fetch the sign-in, because the PKCE secret stays in the guard. But whoever has it could finish the sign-in **with their own ChatGPT account**. The guard refuses that when it already knows the account. At the first sign-in it cannot, so the `confirm` prompt shows the account's email and the sign-in stays unusable until the owner approves it.

## The helper

```text
local-identity-signer chatgpt-enroll KEY
local-identity-signer chatgpt-approve KEY SETTINGS sign-in|confirm OPERATION
```

- `KEY` is a file named `chatgpt-approval-key` in a private folder of the owner. It holds the Secure Enclave's wrapped key, which works only on this Mac and only after Touch ID or the password. It is not the existing `identity-key`, and it signs nothing but these approvals.
- `chatgpt-enroll` prints the public key: the 65-byte uncompressed point as base64url, like the existing `enroll`. The installer must pin it for the guard.
- `chatgpt-approve` prints `approved` and nothing else.

| Exit | Meaning |
| --- | --- |
| 0 | Approved. For `sign-in`, macOS also accepted the link |
| 2 | Wrong arguments |
| 3 | The key or settings file is missing or not safe |
| 4 | Not approved, or too late |
| 5 | The guard is not there, refused, or answered something wrong |
| 6 | Approved, but the browser could not be opened. Start again |

The helper also measures the time since it asked for the challenge with a counter that runs on while the Mac sleeps. Setting the clock back, or approving after a long sleep, does not make an old challenge usable.

A program under the owner's account can still load the key file itself and show its own, misleading prompt. That is a known limit of the design until the programs are signed.

## Checks

```bash
python3 -I -B tests/independent/owner-approval/test_owner_approval.py
```

They run offline on a Mac with a made-up owner, key, browser and guard. No prompt appears. They are not yet in the registered test inventory, which needs owner approval.

The real prompt and the Secure Enclave need a person. `manual_check.py` beside them does that with a temporary test key. On one Mac the approvals passed on 29 December 2026, and Cancel passed in a repeated try:

```bash
python3 -I -B tests/independent/owner-approval/manual_check.py
```
