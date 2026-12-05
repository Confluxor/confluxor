# V03 local runtime acceptance

The candidate retains the V02.8 inventory of 54 applicable suites and registers one additional TLS protocol suite. The six separately gated categories remain in the inventory. Each suite requires a successful child process and its expected count or terminal success marker. Detailed child logs stay under the checkout's ignored diagnostics directory.

| Layer | Entry point and evidence | Verification boundary |
|---|---|---|
| Stock scheduling and protocol fixtures | Registered Workflows executable. Qualified routes use the stock catalog, real scheduler acquisition, independently dispatched reviews and usage reconciliation. Includes separately signed synthetic native funding instruments. | Deterministic protocol fixtures and transactional in-memory persistence. |
| Real TLS and pinned Git | `tests/independent/engineering/test_qualified_tls.py` uses the stock transport against local TLS endpoints under subscription-only, commercial-only, mixed and local-only grants. | Real network/TLS and Git. In-memory scheduler. Wrong peer and trust-root cases exercise release of sensitive inputs. |
| Installed product | `tests/independent/engineering/test_installed_runtime.py` starts the shipped worker against disposable PostgreSQL, authenticates an API principal and exercises the standalone CLI. Four registered methods cover prior journeys, the new funding profiles and paginated source import/revocation. | Requires native process startup, PostgreSQL shared memory and a private socket. |
| Rendered clients | Two existing Chromium suites check engineer and reporting workflows. The engineer portal exercises the authenticated stage graph. | Requires native Chromium service registration. |
| Native helper | The registered Apple suite inspects and exercises its offline native contract. | No live model invocation. |
| Historical controls | Existing Core architecture, private development integrity and immutable migration gates. | The 20 historical migration files and their hashes remain authoritative. |

## Reproducing the regression

From the task branch, make PostgreSQL 17 available on PATH and run the established browser dependency check and full runner.

```sh
python3 -I -B scripts/browser_tools.py --install
python3 -I -B scripts/verify-v02.py
```

The native acceptance condition is 55 applicable suites passed, zero failed, zero unavailable mandatory suites, zero unexpected skips, a stable input digest and six explicitly excluded external/platform categories. Each installed-worker method and both rendered browser summaries must execute. A setup error counts as a failed suite and supplies zero successful test methods. Each wrapper and its nested checks have separate units. [External qualification and deployment gates](v03-live-acceptance-register.md)
