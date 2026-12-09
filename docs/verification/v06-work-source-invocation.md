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

The installed optional hybrid curl ABI has no scoped admission callback for
WorkSources. Selecting `hybrid-required` keeps the operator's library pin and
denies source requests before scheduling native transfer. The existing signed
provider gateway still uses its own bridge contract. A qualified bridge must
gate its native pre-request boundary, preserve credential exclusion before
admission, enforce one request, and support a bounded timeout and abort
contract. Cancellation alone supplies no proof of an external outcome.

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

The existing bridge already checks negotiated TLS, peer verification and the
optional certificate pin in its libcurl pre-request callback. That callback
runs after connection establishment and can veto the request. Returning success
does not acknowledge a socket write. Extending the existing export with an
authority callback and releasing the database fence on callback return would
reintroduce the gap. Holding the fence through `curl_easy_perform` would hold a
scheduler writer across remote processing. The debug callback has no veto and
may expose raw authorization headers, so it cannot supply the missing control.
[Pre-request callback](https://curl.se/libcurl/c/CURLOPT_PREREQFUNCTION.html)
· [Debug callback](https://curl.se/libcurl/c/CURLOPT_DEBUGFUNCTION.html)

A separately versioned, operator-pinned bridge can connect without transferring
HTTP data, verify the exact negotiated connection, then expose a bounded
nonblocking write for one bodyless request. The current workspace/source check
must hold while that write executes and returns. A partial write, pending result
or cancellation is terminal for that connection. Dispose it with no replay and
record uncertainty if any bytes may have left. Read the response outside the
scheduler fence through a vetted HTTP framing implementation. An alternative
would require a separately reviewed, version-pinned libcurl write-path hook
that preserves curl's existing HTTP framing and refuses any deferred write
after custody ends. The native transfer timeout and cancellation callback
support lifecycle cleanup but do not establish that handoff.
[Connect-only mode](https://curl.se/libcurl/c/CURLOPT_CONNECT_ONLY.html)
· [Nonblocking send](https://curl.se/libcurl/c/curl_easy_send.html)
· [Transfer timeout](https://curl.se/libcurl/c/CURLOPT_TIMEOUT_MS.html)

Qualify any new export independently of the existing gateway export against
both disposable database lineages and a synthetic loopback TLS peer. Compare
server application bytes across first-send and between-send withdrawals,
checkpoint changes, stalled and partial writes, timeouts, repeated/late
callbacks, positive Jira and GitHub flows, exact peer negotiation, and
unsupported library pins. Cancellation must prevent a new write after expiry.
An admitted write may already have produced a remote effect and needs an
uncertain outcome when delivery cannot be established. No new native artifact
or native runtime evidence accompanies this source review.

The installed strict client identifies its deterministic local refusal before the service enters the generic HTTP handoff. The durable decision for an otherwise authorized request ends in Denied. A transport that might already have issued a request still retains Unconfirmed. The physical peer fixture verifies both a completed compatible request and zero HTTP application bytes after withdrawal. The POSIX custody fixture requires a private temporary directory reached without a symlink, matching the operator lock contract.
