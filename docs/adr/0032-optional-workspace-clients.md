# ADR 0032 · Optional workspace clients

Status: implemented with scoped local T06 acceptance; live deployment remains gated.

The standalone engineer CLI and optional team portal are clients of the existing
versioned management API. They have no database, inference, source-host credential,
policy or accounting implementation. Small scoped server read projections fill
client visibility gaps; existing mutation contracts remain authoritative.

Ship the CLI as a .NET tool with the existing public PKCE sign-in implementation.
Use an ephemeral interactive session rather than introducing a platform-specific
credential vault. Machine calls read a short-lived bearer on stdin, never arguments.
Machine approval is rejected; interactive approval binds explicit human confirmation
to the rendered exact T05 digest. Publish remains a distinct server operation.

The browser uses pinned public-client registration and PKCE, keeps tokens only in
memory, and clears context on workspace change/logout. Requests use no cookies,
no redirects, bounded responses and deadlines. Context generations prevent a late
response from repopulating a previous workspace. Native controls and accessible
tables carry the same data as visual views.

The management host retains its operations UI default and can omit all bundled
assets or select the team portal. Existing API clients remain independently usable.
No additional provider/platform dependency, persistent credential store or funding
default is introduced. Live issuer configuration, target browser/OS acceptance and
hosted deployment remain explicit evidence gates.

Review presentation binds the displayed evidence to the exact manifest: workspace,
task, run, revision, base commit, diff digest and report digest must agree. The
server exposes the unchanged v1 report digest as additive review metadata. A mismatch
requires fresh review before the client can request approval; the server independently
rechecks publication eligibility. This protects the human review between separate
read responses without duplicating authorization or changing the seal format.

## V09 identity and privilege clarification

The issuer and PKCE requirements in this record apply to explicitly authenticated shared and remote clients. Personal CLI and portal clients use protected transparent sessions on the same management API and remain independently installable. [ADR 0049](0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)
