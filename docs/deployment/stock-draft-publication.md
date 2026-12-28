# Stock draft publication

A successful real draft PR was demonstrated in [PR #60](https://github.com/Confluxor/confluxor/pull/60) and subsequently merged by the owner. This is limited evidence, not general hosted or automatic publishing acceptance. A sealed policy may retain review warnings or explicitly allowed open errors in the reviewed manifest and draft; final required checks and exact human approval remain mandatory. See [current Build lifecycle](../architecture/build-lifecycle-current.md) and [current status](../current-status.md).

The Worker can compose a GitHub draft publisher when an operator explicitly
sets both `CONFLUXOR_MANAGEMENT_GITHUB_PUBLICATION_FILE` and
`CONFLUXOR_MANAGEMENT_GITHUB_PUBLICATION_SHA256`. Leave both absent to
disable the publisher. Only the durable production engineering composition
accepts these settings. Offline and injected rehearsal publishers retain their
own admission rules.

Supply a privately controlled, version-1 JSON file and the independently
recorded SHA-256 of its exact bytes. The workspace, repository key, GitHub
repository ID, name and target branch must match the engineering catalog's
approved draft target. Its reviewers, mirror and engine-owned candidate object
store are inherited from that catalog. Neither the API nor Git endpoint is
client-selectable. Authority is checked against the current selection before
credential use and each repository request, including after local Git scratch
preparation before starting the transfer. Replacing the selection invalidates
the current publisher. If the Worker uses an active credential epoch, that
epoch must remain current.

```json
{
  "version": 1,
  "workspace": "00000000-0000-4000-8000-000000000001",
  "repositoryKey": "project",
  "repositoryId": "123",
  "repository": "example/project",
  "targetBranch": "main",
  "apiTransport": "classical",
  "apiCredentialFile": "/private/service/credentials/gh-api",
  "gitTransport": "https-classical",
  "gitHttpsCredentialFile": "/private/service/credentials/gh-objects",
  "gitHttpsPublicKeyPin": "sha256//AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
  "ssh": null,
  "branchContinuationApproved": false
}
```

The pin and identities above are placeholders. The target branch must be the independently approved target for the installed profile (the value shown is an example only); this example does not authorize publishing to any repository or branch. `apiTransport` accepts
`classical` (verified TLS 1.2 or 1.3) and `hybrid-required` (the qualified
libcurl/OpenSSL bridge). `gitTransport` accepts `https-classical` with a
separate mounted repository credential and the exact Git HTTPS peer SPKI
pin, or `ssh-hybrid`. Strict Git HTTPS refuses because the installed Git
helper cannot attest its own selected group. For `ssh-hybrid` set both
Git HTTPS fields to null and supply these fields under `ssh`:
`clientPath`, `clientSha256`, `hostCheckPath`, `hostCheckSha256`,
`identityPath` and `ed25519HostKey`. The two credential carriers must
differ and sit outside both the engine artifact directory and Git mirror.
POSIX secret files require a private parent directory, mode 0600 and one
hard link. Use independently provisioned, repository-scoped credentials
with only the required GitHub API and transfer permissions.

The existing CLI commands `candidate approve`, `candidate publish` and
`candidate reconcile` retain separate actions. Publication checks the exact
approved manifest, current authorization, repository and base, and creates
only its absent draft ref. The typed API opens a draft PR. A deployment
may set `branchContinuationApproved` only when it controls the approved
branch and draft namespace. The runtime continuation journal still determines
which operation is permitted. A lost Git acknowledgement remains subject
to reconciliation.

[Git SSH binary and peer qualification](../../deploy/crypto/README.md)
