# ADR 0046 · Connection-owned hybrid transport

**Current decision** Owner approved the scoped connection ownership described below. The
installed Npgsql path remains the supported driver. An independently maintained
pre-authentication API must supply the required group before a strict PostgreSQL
profile can become available. The earlier proposal tables are historical.

The candidate implements optional libcurl/OpenSSL for signed gateway and
signed native HTTPS, and a distinct split ABI for guarded typed GitHub and
Jira HTTPS. It also implements a loopback mutually authenticated Envoy hop
and a strict singleton OpenSSH profile for the existing supervised guest
execution path. Git-owned network protocols have independent qualification.
The typed work-source ABI verifies the actual TLS connection before HTTP and
holds current source and credential authority through each bounded write.
Older gateway-only bridge artifacts refuse strict work-source requests.
Independent native ABI and target qualification remain open.
[Exact approval](../verification/v06-owner-approvals/owner-architecture-approval.txt)
· [Supported surfaces and evidence](../deployment/v06-approved-mechanisms.md)
· [Typed source boundary](../verification/v06-work-source-invocation.md#versioned-native-bridge-assessment)

**Historical proposal status** Strict hybrid was unavailable in the earlier routes.

ADR 0020 requires capability-aware cryptography. R-SEC-036 covers verified transport peers and actual connections. R-SEC-038 requires downgrade refusal and R-SEC-039 covers standardized hybrid negotiation and exposure. A deployment selects where hybrid is mandatory. An explicitly compatible classical profile stays available under its existing verification requirements. Tools with no network operation have no TLS negotiation. [ADR 0020](0020-cryptographic-agility-and-post-quantum-readiness.md) · [Canonical qualification contracts](../audit/v1-qualification-contracts.md#v06-architecture-and-preventive-prerequisites)

## Preferred connection ownership

| Scope | Proposed owner and operation binding | Blocking implementation predicate |
| --- | --- | --- |
| Provider HTTPS | A version-locked libcurl build using a maintained OpenSSL backend can own request framing, TLS and connection lifetime. On a scoped HTTPS request use the connection-established prerequest callback, obtain its current OpenSSL session when available, read the negotiated group and reject absent or unsuitable evidence before sending authorization headers or the body. Keep URI, hostname, peer trust and the existing qualification pin attached to that same transfer. | Qualify that the selected libcurl version exposes the active SSL object inside the callback for every permitted transport. Start with fresh TLS 1.3 connections, redirects/proxies/0-RTT/resumption disabled, bounded cancellation and no credential callback until the recipient is trusted. Native signed AWS and OpenAI routes require actual SDK transport injection with the same controls. |
| Management ingress | A version-locked Envoy deployment can own ingress TLS, configure a singleton hybrid group and report the selected group per downstream request. Require the chosen group at the handshake, strip client-supplied attestation and admit requests at the Worker only on a separately authenticated private ingress hop. Keep ingress cert custody, caller identity and downstream group evidence distinct. | The ingress becomes a credential-bearing trusted process. An authenticated and operation-bound provenance channel to the Worker still needs design and implementation. Kestrel continues to enforce its existing TLS and identity policy. Require equivalent trusted direct/native composition or a qualified packaged ingress per target. |
| PostgreSQL | A separate maintained libpq/OpenSSL adapter could own the actual PostgreSQL connection, preserve `verify-full` and SCRAM, obtain the group from libpq's OpenSSL session, and bind evidence to the physical checkout executing SQL. | Ordinary libpq status inspection is after login. It cannot supply before-credential enforcement by itself. Require a maintained restriction verified to apply before auth on every physical connection, then read that same connection's group. Preserve transaction, role/catalog verification, cancellation, rollback, discard and commit uncertainty semantics. PostgreSQL 17 and 18 expose different server group settings. |
| Managed tools and work sources | Stock local managed tools operate on scoped snapshots, so have no wire group. Networked GitHub and Jira reads are typed application requests that could use the same qualified HTTPS owner and verify the registered API origin before sending its connector credential. Git branch publication uses the Git process and therefore requires a separate connection integration. | Qualify per-recipient request/redirect boundaries and durable source or publication intent on these calls. Opaque SDK and Git-owned connections cannot inherit transport evidence from a preliminary probe or a different connection. |
| Remote execution | The pinned OpenSSH client owns the Hyper-V session. A supported client/server pair can restrict key exchange to `mlkem768x25519-sha256` before user authentication and transfer. Keep strict host-key checking, isolated SSH configuration, source address, exact command, no multiplexing/agent forwarding and the existing guest launch fence. Capture actual negotiated evidence for that session and preserve it through rekey. | Qualify available native Windows binaries on both architectures and a versioned per-session selected-algorithm signal tied to the same supervised invocation. A helper exit leaves guest termination to the guest broker and its ownership proof. The existing classical approval does not grant a hybrid exception. |

The HTTPS prerequest callback exists before the HTTP request, and the TLS session pointer is conditional on backend and connection state. Envoy added downstream and upstream selected-group formatters in 1.39. A TLS proxy changes the ingress trust boundary. A libpq connection changes the database driver and TLS ownership. Restrict which protocols and backends are in the qualified distribution. Negotiate cancellation, connection closure and disposal with each owner. Independently reconcile signed binary provenance, supported OS and architecture, transitive libraries, licences, notices and the shipped CBOM before adoption. [libcurl prerequest](https://curl.se/libcurl/c/CURLOPT_PREREQFUNCTION.html) · [libcurl TLS session](https://curl.se/libcurl/c/CURLINFO_TLS_SSL_PTR.html) · [Envoy group formatters](https://www.envoyproxy.io/docs/envoy/latest/version_history/v1.39/v1.39.0) · [libpq TLS support](https://www.postgresql.org/docs/17/libpq-ssl.html) · [PostgreSQL 18 group policy](https://www.postgresql.org/docs/18/runtime-config-connection.html#GUC-SSL-GROUPS) · [OpenSSH hybrid key exchange](https://www.openssh.org/pq.html)

A single native OpenSSL dependency would give a common group query where Orchestrix can own the connection. It would still require separate maintained HTTP, PostgreSQL and SSH protocol ownership. The alternatives are an approved native driver integration per application protocol, a separately trusted ingress, or retaining strict refusal where there is no qualifying product seam. A plaintext forwarding service, a separate probe or a requested group alone cannot carry the trust decision.

## Executed proof and decision

The additive native library fixture links the installed OpenSSL 4.1.0 and uses paired in-memory BIO peers with separate TLS ownership and synthetic trust. It queries `SSL_get_negotiated_group` and `SSL_group_to_name` on the same client object that writes the successful request. The peer reads its exact bytes. A completed authenticated classical handshake is refused before the fixture writes a request. A wrong hostname and an unrelated trust root fail during the handshake. These four checks do not exercise the product HTTP, Kestrel, Npgsql or SSH stacks and do not qualify an OpenSSL distribution. [OpenSSL group negotiation](https://docs.openssl.org/3.5/man3/SSL_CTX_set1_curves/) · [OpenSSL group names](https://docs.openssl.org/3.5/man3/SSL_group_to_name/)

Owner decisions are the allowed native library and redistribution model, the supported deployment profiles for a trusted ingress, and whether a PostgreSQL driver change is in scope. Select any required remote execution handshake profile independently. Until then, each requested strict product capability refuses under its existing path. [OpenSSL fixture](../../tests/independent/crypto/native-group/connection.c) · [Transport inventory](../architecture/cryptographic-inventory.md)

## Overnight transport evidence and adoption decisions

The synthetic HTTPS check linked libcurl 8.23.0 and OpenSSL 4.1.0 on
Darwin ARM64. It verified a locally issued chain and host name before
the libcurl prerequest function queried that easy handle's active
OpenSSL session. The peer received the exact synthetic authorization
and body on the hybrid group. The same callback denied a completed
X25519 negotiation before any HTTP bytes reached the peer. A wrong name
and unrelated root failed before callback admission. This exercises one
fresh HTTP/1.1 transfer with proxies, redirects, TLS resumption and
reuse disabled. Production SDK injection, runtime packaging, deadline
behavior and independent qualification remain open. The stock routes
continue to deny unsupported strict configurations. [Fixture](../../tests/independent/crypto/native-curl/prerequest.c) · [Prerequest callback](https://curl.se/libcurl/c/CURLOPT_PREREQFUNCTION.html) · [TLS session limitations](https://curl.se/libcurl/c/CURLINFO_TLS_SSL_PTR.html)

| Path | Recommendation and alternative | Proof boundary, implementation and owner decision |
| --- | --- | --- |
| Provider HTTPS and typed work-source HTTPS | Approve an optional pinned libcurl/OpenSSL HTTP transport, starting with HTTP/1.1 TLS 1.3 and a singleton configured group. Keep the managed classical transport. A supported managed selected-group API could replace the new native dependency when available. | Bind the group to the actual authenticated transfer before headers/body. Preserve CA and hostname verification, registered endpoint, qualification pin, cancel/disposal and no resume/proxy/redirect defaults. Bound retries to new transfers. Azure-like generic HTTPS, OpenAI-compatible, Jira/GitHub and signed AWS requests require route-specific integration and fidelity tests. Owner approves binary/source distribution, platform matrix, licence/notice and transitive supply-chain burden. |
| Management ingress | Evaluate a pinned Envoy composition with singleton TLS group and an authenticated egress hop for the Worker. Keep direct Kestrel for permitted profiles. An independently qualified native managed TLS owner could supply the direct strict path. | Require TLS 1.3, qualified peer identity/trust and selected downstream group per request. Specify proof format, exact request/digest, replay and pooled multiplexed-hop binding, nonce lifetime, trust pinning, cancellation, reconnect and fail-closed behavior. Audit-log formatting is an observation rather than a request authorization channel. Reject inbound client attestations. The owner must approve the credential-bearing trust boundary and placement. [Envoy access log formats](https://www.envoyproxy.io/docs/envoy/latest/configuration/observability/access_log/usage) |
| PostgreSQL | Retain Npgsql and request supported per-physical-connection TLS group policy and selected-group evidence before startup/authentication. Continue scoped evaluation of an explicit libpq adapter if this extension is unavailable. | Npgsql 10 exposes an options callback for `SslStream` and supports CA rotation callbacks. The documented API has no group profile or group accessor. A PostgreSQL singleton server setting enforces server policy, while client qualification still needs actual connection assurance before credentials. libpq post-login TLS getters cannot supply this on their own. A replacement requires separate approval and parity for verified physical checkouts, VerifyFull/SCRAM, TLS floor, pool/discard, data and types, migration and role checks, SQL cancellation, transaction ownership and uncertain commit recovery. [Npgsql API](https://www.npgsql.org/doc/api/Npgsql.NpgsqlSlimDataSourceBuilder.html) · [PostgreSQL group policy](https://www.postgresql.org/docs/18/runtime-config-connection.html) |
| Git transfer | Separate paths for typed HTTPS API calls and Git-owned transfers. Qualify a verified Git HTTPS owner with enforced named groups, or approve a separately constrained SSH Git transport. | Preserve exact Git host, repository, credentials and candidate/claim. The existing subprocess has no approved TLS session evidence channel. Validate credential helper timing and transport re-use or rekey with the exact supervised invocation. Approval covers any added Git helper, native binary or credential path and its independent deployment. |
| Remote execution | Keep the pinned OpenSSH client and evaluate a dedicated singleton `KexAlgorithms=mlkem768x25519-sha256` profile with per-invocation group proof. Keep the separately allowed classical profile. | OpenSSH 10.5p1 on the reference Mac parsed the strict singleton effective configuration without opening a connection. Qualify host-key pins and user-auth timing, selected evidence at the same session's initial KEX and rekey, dedicated known hosts, no multiplexing/agent forwarding, exact commands and guest cleanup. Approve native x64/ARM64 binaries and bound debug/evidence treatment before adoption. [OpenSSH hybrid groups](https://www.openssh.org/pq.html) |

The curl test source archive matched SHA-256
`8dadd7d2536a314f982ad05a651b713f426bf7d02cc2c76cffb9796f2218e6c5`,
which Buildroot published after signature verification. Its local build
was disposable. The curl licence and OpenSSL Apache-2.0 terms, any
transitive notices, binary signing and all supported target operating
systems and architectures require review for distribution. No production
dependency or peer configuration changed. [curl release archive](https://curl.se/download.html) · [Buildroot source digest](https://lists.busybox.net/pipermail/buildroot/2026-October/814216.html) · [curl licence](https://curl.se/docs/copyright.html) · [OpenSSL licence](https://www.openssl.org/source/license.html)

The stock Git branch adapter accepts an explicit classical HTTPS peer SPKI
pin for its exact repository URL. Its separately qualified POSIX hybrid
OpenSSH route restricts initial exchange and rekeys to the singleton approved
group. The pinned host helper checks the initial connection's group before
allowing user authentication, and final evidence checks the same Git
invocation's negotiated groups. Strict Git-owned HTTPS remains unavailable
until its actual helper can enforce the required group before authentication.
Both Git paths retain independent target qualification. Provider HTTPS and
guest SSH supply evidence for their own connections.
