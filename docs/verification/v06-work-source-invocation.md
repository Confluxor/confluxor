# V06 work source invocation authority

Managed sync records the source decision before connector use. A second bounded
scheduler transaction checks the exact acknowledged request, source binding,
checkpoint, freshness, current workspace administrator and request credential
epoch. It releases the scheduler writer fence after starting the compatible
HTTP operation. The connector performs one Jira search or three independently
authorized GitHub requests, including repository identity confirmation. The
compatible handler assigns one fresh HTTP/1.1 connection per request, excludes
redirects and proxies, and refuses connection replay. The transport start is the
application's send boundary. DNS, TLS and remote processing are asynchronous.
After an uncertain handoff the Worker requests cancellation, retains the
unconfirmed decision and leaves the checkpoint for reconciliation. Connector
results can commit only through the existing current-authority import path.

The installed optional hybrid curl ABI has no scoped admission callback for
WorkSources. Selecting `hybrid-required` keeps the operator's library pin and
denies source requests before scheduling native transfer. The existing signed
provider gateway still uses its own bridge contract. A qualified bridge must
gate its native pre-request boundary, preserve credential exclusion before
admission, enforce one request, and support a bounded timeout and abort
contract. Cancellation alone supplies no proof of an external outcome.

The independent fixture exercises the actual Jira and GitHub adapter paths
against a synthetic handler with no outbound connection. It covers the success
paths, source withdrawal before the first request and between requests, a
changed checkpoint before GitHub confirmation, cancellation after an uncertain
handoff and denial through the installed bridge's current WorkSources binding.
The same acceptance fixture can select either disposable PostgreSQL lineage.
Native execution and network transport qualification remain pending.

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
