# Optional native HTTPS distribution inputs

The source bridge is `hybrid-curl.c`. Install the native bridge and its
dependency closure outside repository and agent write authority. The Worker
requires the exact absolute library path and independently supplied SHA-256.
The built bridge also verifies the loaded OpenSSL backend and exact versions.
The exact bridge pin is libcurl 8.23.0 and OpenSSL 4.1.1 with asynchronous DNS.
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
