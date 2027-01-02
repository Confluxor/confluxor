# Personal sender: one call over an open private connection

Issue #55. The personal sender first asks the guard on a private Unix socket, and the same connection then carries the
call to OpenAI. The native HTTPS library does this with `ox_curl_transfer_connected_v1` in
[`deploy/crypto/hybrid-curl.c`](../../deploy/crypto/hybrid-curl.c). The [personal sender under its own account](personal-sender.md) uses it. Nothing installs that sender yet.

It takes the open socket first, then the same arguments as `ox_curl_transfer_revocation_v2`. TLS 1.3, X25519MLKEM768, the
certificate, name and revocation checks and the 1 to 900 second limit are the same.

- **Destination:** the URL must start with `https://api.openai.com/`. No name is looked up and no other connection is
  opened. If libcurl asks for a second connection, it gets none.
- **Who closes the socket:** the caller, as usual, after the call. The library works on its own copy and closes that copy
  before it returns. A program that starts in the meantime cannot inherit the copy.
- **One call per connection:** the library ends the connection before it returns, whatever the result, also when it
  refuses an argument. The guard sees the end even if the caller closes its socket later.

A .NET caller keeps the handle alive during the call and disposes the socket afterwards:

```csharp
using (socket)
{
    var held = false;
    try
    {
        socket.SafeHandle.DangerousAddRef(ref held);
        result = connected((int)socket.SafeHandle.DangerousGetHandle(), url, ...);
    }
    finally { if (held) socket.SafeHandle.DangerousRelease(); }
}
```

Do not use `SetHandleAsInvalid()`. .NET then never frees the handle, and a later `Dispose()` does not return.

| Result | Meaning |
| --- | --- |
| 0 | The provider answered. Its HTTP status is in `status`. |
| 43 | Refused before sending: not a private stream socket, or a missing or wrong argument. |
| 7 | Refused before sending: the socket has no other side any more. |
| 82 | Refused before sending: the root or the revocation list is missing, unusable or over 8 MiB. |
| 60, 35 | The certificate, name or revocation check failed, or TLS did. No request was sent. |
| 28, 42 | The time limit passed, or the caller cancelled. The request may have been sent. |

**Time limit:** on macOS, libcurl 8.23.0 uses `CLOCK_MONOTONIC_RAW`. It keeps counting while the Mac sleeps and ignores a
changed date. On Linux, time spent suspended does not count, and a socket whose other side has gone may fail later than
on macOS, with another code. Windows builds do not have this function.

**Check:** `tests/independent/crypto/native-curl/test_connected_socket_transfer.py`, on macOS. It uses synthetic
certificates and contacts no provider. Its first lines say which inputs it needs. The real guard, the real provider, Linux
and a real Mac sleep are not covered.
