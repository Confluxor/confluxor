# V05 identity policy and key lifecycle

The identity-only candidate `903eb855110434f99834eb0f824bba0632dbd636` implements R-SEC-005 and parts of R-T01-001–003, R-SEC-001–004 and R-SEC-037–039. This local scope includes per-key algorithm binding, overlapping RSA pins, immediate issuer/key/principal withdrawal on subsequent API requests, strict expiry and skew, independent transport/signature requirements and unsupported-version denial. [Configuration](../configuration.md#identity-policy-and-trust-withdrawal)

From the candidate root, the registered command was:

```sh
python3 -I -B scripts/verify-v02.py --only portable-CoreApiIdentity --only portable-T01Identity --only tests-independent-identity-test_issuer_lifecycle
```

The fixed-input summary is `/private/tmp/orchestrix-v05-identity/diagnostics/v02/verification-sckpfq8m/summary.json`. Both portable executable scenarios passed. The route suite ran two Python tests. The stock route handlers on loopback, with a synthetic TLS handshake feature, passed signed-token scope, client, type, signature, principal and live withdrawal assertions. The HTTPS worker stopped before readiness. The registered command exited 1. All three suites were attempted. The failing startup was independently reduced to the macOS cryptographic backend failing at temporary Keychain creation while loading the fixture TLS private key. The native stock HTTPS test remains mandatory.

The exact-candidate API harness builds used 7 projects for synthetic transport and 6 for the stock HTTPS worker, each with four existing warnings and zero errors. The artifact includes a clean build of the portable identity checks as well. The candidate passed Git whitespace and private development integrity checks against integrated V04. No product inference, hosted login, publication, Docker access or spending occurred.

An earlier route fixture using full ASP.NET builder defaults stalled before listener startup. Using the minimal server builder, as the management host does, allowed actual HTTP route execution within the sandbox. Both failed fixture attempts and the sanitized startup diagnosis are retained in the local `diagnostics/v05` directory. The stock listener's temporary Keychain prerequisite remains separate from the fixture correction.

Host and live qualification still cover real issuer registration, rollover, revocation distribution, application clocks, protected supervisor file delivery and target transport negotiation. Scheduler authority for existing jobs still depends on workspace membership, work-source and lease fencing. Live issuer withdrawal prevents subsequent management authorizations. The operator should account for any effects already dispatched.
