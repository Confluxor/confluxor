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
