# ADR 0031 · Isolate Git metadata at the publication boundary

Status: implemented for T05; local SHA-1/SHA-256 transfer verified on macOS ARM64.

A trusted executable and destination URL do not neutralize repository-local Git
configuration. A synthetic `url.*.pushInsteadOf` redirected the original publisher's
push despite clearing global/system configuration. Source config can also affect
transport, credential helpers and revision interpretation.

Review and publication now create disposable bare Git metadata with an empty template,
a cleared environment and read-only source object alternates. They never load source
hooks, replacements, grafts, worktree configuration, helpers or URL/HTTP settings.
Review reads only named loose or packed refs and the local `core.bare` boolean through
an explicit `--no-includes --file` config read. Symbolic review refs, shared commondir
layouts and unsupported ref storage fail closed. Git capability is detected through
successful initialization with the required object format. Source objects and approved
refs remain engine-owned and unavailable to workload writes.

Publication sets verified TLS, disables redirects/helpers and limits transport to HTTPS.
The purpose-bound credential exists only in the publisher process environment and HTTP
request. The no-existing-ref lease prevents branch replacement. GitHub remains an
optional Worker adapter; Core has no Git executable or platform dependency. Native
Windows behavior is unverified; existing Unix candidate-store support is unchanged.

Git documents read-only object alternates and quoted path syntax in its
[environment contract](https://git-scm.com/docs/git) and the separation of object,
ref and configuration files in [repository layout](https://git-scm.com/docs/gitrepository-layout).

The publisher rechecks remote repository identity, base, candidate and current authority
after acquiring the durable create claim. A new HTTP 201 must describe an open draft.
GitHub's branch-based PR operation still provides no atomic expected-base/head condition.
Response mismatches fail closed and preserve uncertainty; a deployment must control
concurrent privileged remote changes. This is not a claim that an external effect can
be undone after a remote race. The claim/no-receipt procedure never automatically retries
POST. [T05 acceptance and limits](../verification/t05-acceptance.md).

## V05 candidate evidence

Git commands reject nested alternate object directories before executing against the approved repository or writing private Git objects. The publisher verifies current authorization before resolving credentials and again before the first remote read. An approved intent still requires a unique durable create claim and a validated receipt. A success flag alone cannot yield a successful API response. Source object storage and its directories must remain inaccessible to workloads. Hosted ref movement and lost external acknowledgements still require qualification.

## V06 helper and scratch ownership

The Worker records exact scope ownership before private Git metadata or
artifact staging is created. It acknowledges the created directory identity,
records each helper intent, and checks native lifetime before retirement.
POSIX uses a Python supervisor, a nonblocking descriptor lock shared with
the trusted Git process, and a bounded process group. Windows keeps
preventive Job Object assignment and gives each invocation a unique
queryable native object. A durable retirement marker supports interrupted
deletion. Product startup refuses ambiguous ownership and leaves historical
unattributed scratch for specific operator review.
[Windows Job Object lifetime](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)
