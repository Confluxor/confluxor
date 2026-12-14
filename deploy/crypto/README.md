# Optional native HTTPS distribution inputs

The source bridge is `hybrid-curl.c`. Install the native bridge and its
dependency closure outside repository and agent write authority. The Worker
requires the exact absolute library path and independently supplied SHA-256.
The built bridge also verifies the loaded OpenSSL backend and exact versions.
The exact bridge pin is libcurl 8.23.0 and OpenSSL 4.1.1 with asynchronous DNS.
The signed gateway uses the original single-transfer export. Strict typed
GitHub and Jira use separate version-1 connection, send, receive and close
exports in the qualified artifact. A gateway-only build cannot authorize a
strict typed source transfer.
Use a current independently qualified patched build before distributing a
release. Updating the accepted tuple requires rebuilding and verifying each
applicable platform artifact and peer behavior.

| Input | Source identity | Licence and distribution input |
| --- | --- | --- |
| curl 8.23.0 | `curl-8.23.0.tar.xz`, SHA-256 `8dadd7d2536a314f982ad05a651b713f426bf7d02cc2c76cffb9796f2218e6c5` | curl licence, packaged COPYING and upstream source signature |
| OpenSSL 4.1.1 | `openssl-4.1.1.tar.gz`, upstream SHA-256 `cb6a1080edd2f71fd0cf785d57df479fe67998aa166151f407cb50e50db8fc62` | Apache-2.0, packaged LICENSE.txt and NOTICE where applicable, source release and upstream signature |
| Envoy 1.39.6 | Upstream release tag `v1.39.6` | Apache-2.0 with image-specific notices. OCI manifest and per-architecture digest, BoringSSL, base image and resolved transitive packages still require an exact receipt. |
| OpenSSH | Independently pinned guest executable under the existing trusted binary policy | Native architecture, upstream package and dependencies. Use the installed native archive's licence and redistribution notices. |
| Darwin ARM64 proof | libcurl static archive linked into the bridge, static OpenSSL 4.1.1 libraries, zlib, system frameworks and libSystem | Host reference only. Native dynamic dependency hashes and final packaged graph require separate provenance evidence. |

[libcurl releases](https://curl.se/download.html) · [curl licence](https://curl.se/docs/copyright.html)
· [OpenSSL release and signed checksums](https://github.com/openssl/openssl/releases/tag/openssl-4.1.1)
· [Envoy release](https://www.envoyproxy.io/docs/envoy/v1.39.6/version_history/v1.39/v1.39.6)
· [OpenSSH licence](https://www.openssh.com/license.html)

Supply exact platform linker inputs and inspect the resulting artifact before
loading it. Check source signatures and the installed binary, review transitive
licences, preserve original notices, and capture the platform SBOM/CBOM inputs.
The solution build does not package native transport binaries.

### ChatGPT OAuth certificate revocation

The native macOS chain evaluator may return unknown revocation status for a
CRL-only issuer even when ordinary TLS succeeds. Leave the default platform
transport fail-closed. An authorized deployment can instead select the
versioned native revocation profile for OAuth credential commands by pinning all
four inputs:

- `CONFLUXOR_CHATGPT_OAUTH_TRUST_ANCHOR_DER` and
  `CONFLUXOR_CHATGPT_OAUTH_TRUST_ANCHOR_SHA256`
- `CONFLUXOR_CHATGPT_OAUTH_CRL_BUNDLE_PEM` and
  `CONFLUXOR_CHATGPT_OAUTH_CRL_BUNDLE_SHA256`

Use one independently approved DER root and a current issuer-signed PEM CRL
bundle covering the chain. Use canonical paths in operator-controlled custody.
Refresh and independently pin the bundle before its earliest expiry and after
the issuer changes chain. The process does not download trust inputs, change
global trust, or continue after a missing export or failed check. Pin the
reviewed hybrid library using the existing native library controls. A bridge
without `ox_curl_transfer_revocation_v1` cannot serve this profile.

The selected profile still checks the actual peer hostname and chain, TLS 1.3,
X25519MLKEM768, and a fresh connection. OpenSSL verifies the CRLs in that
connection's trust context. Unavailable, invalid, stale or revoked results
fence transmission. Only the exact OpenAI OAuth endpoints are eligible.
The profile does not change inference, work-source or database transports.

### Git branch transfer over supervised OpenSSH

A trusted POSIX deployment can supply a per-repository `GitOpenSshProfile`
on a `LocalGitReviewTarget` with `Transport = Ssh` and
`RequireHybridTransport = true`. The profile requires canonical paths and
independent SHA-256 pins for the OpenSSH client and host checker, a dedicated
owner-only SSH identity in a private directory, and the peer's public
Ed25519 key (the base64 field of its OpenSSH public key). Executable paths
and private storage follow the existing service ownership rules. Paths
used in the nested OpenSSH invocation support ASCII letters, numbers,
slashes, periods, hyphens and underscores. The profile targets the exact
configured repository on github.com. The GitHub API credential remains
in the separate typed API channel.

Build the checker from the source in this directory on the target platform.

```sh
cc -std=c11 -O2 -Wall -Wextra -Werror git-ssh-known-host.c -o git-ssh-known-host
```

OpenSSH only offers `mlkem768x25519-sha256` and `ssh-ed25519`. The checker
receives the actual peer key and host from OpenSSH. It returns the
independently configured known-hosts entry only after checking the selected
KEX record in that client's private log. OpenSSH verifies the peer's key
signature before public-key user authentication. Git retains its isolated
object source and exact create-only branch refspec. After the process
exits, Worker requires complete exchange and rekey evidence and successful
Git acknowledgement. A failure after dispatch leaves the claim available
for the existing reconciliation mechanism. Scratch ownership covers the
private log and its retirement after interruption.

The additive Git SSH harness uses a loopback peer and a fixture client
which redirects the destination TCP socket and requests frequent rekeys.
It exercises the actual Worker branch adapter. Build the adjacent
`GitSshTransport.csproj` in Release and run `peer.py` with the harness DLL,
compiled host checker and canonical private scratch parent. The
verification-only peer requires AsyncSSH with ML-KEM support. The sibling
`classical_https.py` exercises the installed Git client, smart HTTP
backend, certificate verification and per-URL public key pin.

Installed Git 2.56.1 on reference Darwin links its HTTPS helper to Apple's
libcurl 8.7.1/SecureTransport. Git exposes CA, protocol and peer-pin
configuration but does not expose the negotiated group or a pre-request
callback to that subprocess's caller. Strict Git HTTPS continues to refuse.
The separate libcurl/OpenSSL bridge qualifies its own HTTPS requests.
Linux, Windows, packaged executables, provenance and supported-platform
native qualification remain tracked independently.

### Installed Envoy ingress qualification

The upstream v1.39.6 tag points to `aacd0340210b536e99ec44ebe59ab9d16b259552`. The release ships standard Linux aarch64 and x86_64 executables. The standalone signer fingerprint is `0AFCE836BA4D1D35763C8523D8CDC3750181F31F`. Obtain the executable from the upstream release and authenticate its digest using the signed manifest and the key at this exact tag. The qualification runner pins the two standard executable digests. [Release assets](https://github.com/envoyproxy/envoy/releases/tag/v1.39.6) · [Release public key](https://raw.githubusercontent.com/envoyproxy/envoy/aacd0340210b536e99ec44ebe59ab9d16b259552/releases.asc)

On a disposable supported Linux host with the approved executable, .NET 10 and a hybrid-capable OpenSSL client, run:

```sh
python3 -IB tests/independent/crypto/installed-envoy/verify.py --envoy "$ENVOY_1396"
```

The exercise creates ephemeral local PKI and uses only loopback. It renders the production Envoy template with disposable paths, validates the config and verifies its actual TLS hop into the Worker's Kestrel ingress. It checks the negotiated group, external peer, hop client pin, private nonce replay and refusal of forged request evidence. The JSON result identifies passed checks and explicit failures. Exit 78 indicates a blocked prerequisite. `--preflight` checks availability; `--receiver-only` qualifies the private receiver independently. Neither partial mode establishes installed Envoy acceptance.

Use `--envoy "$ENVOY_1396" --rollover` to qualify the versioned trust
transition separately. It keeps a former authenticated socket open across
the fence, observes that socket and both processes drain, exercises approved
restoration, and replays interrupted replacement activation. [Ingress trust rollover](../../docs/verification/v06-ingress-trust-rollover.md)

The upstream release inventory contains no Darwin binary. The matching macOS development run verified the signed release checksum list, both Linux artifact digests and four preflight/client cases. Standalone Envoy execution requires a supported Linux environment. On the sandboxed macOS development host, Kestrel's synthetic private identity also requires unavailable temporary Keychain access.
