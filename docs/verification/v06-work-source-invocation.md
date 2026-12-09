# V06 work source invocation authority

Managed sync records the source decision before connector use. The connector
performs one Jira search or three independently authorized GitHub requests,
including repository identity confirmation. The compatible stock handler
assigns one fresh HTTP/1.1 connection to the exact request. Its post-TLS
plaintext filter binds the verified connection to that request and activates the
socket write guard. Each subsequent TLS record is sent by one synchronous
nonblocking socket call while a bounded scheduler transaction holds current
source/administrator authority. The transaction checks the acknowledged request,
source binding, exact checkpoint, freshness, administrator membership and
request credential epoch. A configured epoch must provide the existing
interprocess shared rotation lease, including TLS-only epochs. The Worker holds
it through each socket call. A busy or unsupported coordinator withholds the
write. Deployments without a configured epoch still use the same identity and
scheduler fence. DNS, TLS negotiation and response reads run outside this fence. Redirect, proxy, session resumption and connection reuse are
disabled. Partial, withheld and would-block sends close the connection and
retain uncertainty if a record may already have been sent. The durable outcome
also retains uncertainty when an earlier GitHub request started and a later
request or import lacked authority. There is no replay.
A successful socket write acknowledges acceptance by the local transport.
Connector results can commit only through the existing current-authority import
path. [Plaintext filter](https://learn.microsoft.com/dotnet/api/system.net.http.socketshttphandler.plaintextstreamfilter)
· [Nonblocking socket](https://learn.microsoft.com/dotnet/api/system.net.sockets.socket.blocking)

An older gateway-only bridge has no scoped send lifecycle for WorkSources.
Selecting `hybrid-required` with that artifact denies source requests before
native transfer. The signed provider gateway continues to use its original
export. The typed work-source bridge has its own versioned connection and
bounded I/O lifecycle under the same library trust policy.

The independent fixture exercises the actual Jira and GitHub adapter paths.
Eleven deterministic cases pass with synthetic HTTP and socket callbacks. These
cover source withdrawal during deferred connection preparation, each GitHub
request, a changed checkpoint, partial writes, and a scheduler writer racing
an admitted physical send. Both disposable PostgreSQL lineages are enumerated
for the same cases and await native execution. A separate POSIX fixture passed
against the real shared rotation lease on Apple Silicon. It excluded an
exclusive writer during socket invocation and withheld writes while the
coordinator was busy or unavailable.

The independent Python/OpenSSL loopback peer passed both stock .NET HTTP/TLS
checks on Apple Silicon. It received the authorized Jira GET and observed zero
application bytes when source authority was withdrawn after TCP connect and
before the TLS handshake. The client verified the synthetic peer hostname and
leaf digest. The earlier in-process TLS server could not create a temporary
macOS Keychain for its synthetic certificate. The independent peer uses a
disposable PEM certificate and preserves the stock client socket path. Native
PostgreSQL, other operating systems and the strict bridge remain unverified.

Run the loopback check with
`python3 -I -B tests/independent/governance/work-source-invocation/test_loopback_tls.py -v`.

## Versioned native bridge assessment

Guarded strict GitHub and Jira HTTPS is in the approved ADR 0046 scope. The
gateway-only bridge checks negotiated TLS, peer verification and the optional certificate pin on the
connection used by libcurl. The upstream pre-request callback runs after TLS
and before the HTTP request. Its return allows or aborts the transfer and
provides no acknowledgment of the physical write. Releasing the authority
fence when the callback returns loses that protection. Holding the scheduler
writer across the entire transfer does not preserve the bounded per-write
contract. The progress callback is periodic and the debug callback provides
observation without veto. [Pre-request callback](https://curl.se/libcurl/c/CURLOPT_PREREQFUNCTION.html)

A separate versioned ABI preserves the same libcurl/OpenSSL TLS owner. In
the retained libcurl 8.23.0 source, the pre-request callback runs before the
`CONNECT_ONLY=1` branch skips HTTP. Verify the host, peer and negotiated group
inside that callback while the TLS session is attached. Keep the verified
easy handle and its physical connection for subsequent use. Setup takes only
the exact connector endpoint and approved trust. It does not take the bearer
or HTTP bytes.

The WorkSource handler feeds the verified session to stock .NET HTTP/1.1
framing through a required in-process stream adapter. Public connector
identity remains the validated HTTPS origin. The internal framing URI enables
HTTP framing over the already protected stream. The only connection callback
opens the exact allowed HTTPS origin on the native bridge. There is no
plaintext socket or alternate connection path. The bridge exposes a bounded
nonblocking `curl_easy_send` for each
write of the one bodyless request. The workspace/source writer and shared
credential rotation lease must hold while that call executes and returns.
Short writes, would-block, cancellation or send errors close the handle
without replay and retain uncertainty if application bytes may have left.
Use `curl_easy_recv` for the bounded response outside the writer. Keep any
read waiting outside the scheduler and credential fences, and prove that no
authenticated bytes are written after custody ends.
[Connect-only mode](https://curl.se/libcurl/c/CURLOPT_CONNECT_ONLY.html)
· [Nonblocking send](https://curl.se/libcurl/c/curl_easy_send.html)

The eight disposable strict TLS checks cover positive Jira and GitHub, the
independently negotiated approved group, actor withdrawal and busy epoch with
zero HTTP bytes, a withdrawn subsequent GitHub handoff, wrong host and group,
and unresolved response closure without replay. The guarded write calls
the actual POSIX shared lease and excludes an exclusive rotation writer.
The existing 13 connector checks retain the compatible and partial-write
contracts. An artifact with only the original gateway export retains the
definitive strict refusal. The compiled native fixture has distinct legacy
and portable cases and uses a second physical connection to probe the actual
scheduler writer. Native PostgreSQL and exact installed artifacts remain
unqualified.

Run the strict synthetic loopback check with
`python3 -I -B tests/independent/governance/work-source-invocation/test_hybrid_loopback.py ASSEMBLY EXACT_SPLIT_BRIDGE`.
The test peer requires a Python/OpenSSL combination exposing its negotiated
group. The POSIX custody fixture requires a private temporary directory
reached without a symlink.
