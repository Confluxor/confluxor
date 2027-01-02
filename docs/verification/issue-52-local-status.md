# Issue #52: local status checks

Base: `dev` at `e9a9f64589ed1968411a71a01202e28951325d3f`. Apple Silicon Mac, .NET SDK 10.0.405, PostgreSQL 17.12.

## Cause

The `portal` command held an exclusive lock on the profile's `installation` file until its window
closed. `status` and `stop` needed the same lock, so both ended with the general filesystem,
process or TLS message. Damaged settings and wrong file permissions ended with that message too.

## Change

- `status` takes no lock, writes nothing and reports each part with its own code and next step.
- `portal` releases the lock before it opens the window.
- A command that finds the profile in use says so.
- A problem that comes from an exception has a `Cause:` line with the exception type and a code. The
  message is left out because it can hold paths. PostgreSQL states outside a short list show as `other`.

## Tests

`tests/independent/distribution/MacLocalStatus` uses temporary profiles, a stand-in for launchctl,
a stand-in Worker and, with `--native-postgres`, a disposable PostgreSQL cluster.
Use a scratch directory whose parents are not writable by other accounts.

    dotnet run --project tests/independent/distribution/MacLocalStatus -- ABSOLUTE_SCRATCH_DIRECTORY --native-postgres

| Check | Result |
| --- | --- |
| New checks on the old code, without PostgreSQL | exit 1: 1 passed, 20 failed |
| New checks after the change, with PostgreSQL | exit 0: 22 passed, 0 failed |
| Portal check with only the lock release removed | exit 1, as expected |
| `MacLocalNamedProfiles` | exit 0: 10 passed |
| `MacLocalSetup --offline` | exit 0: 8 groups passed |
| `scripts/verify.sh` | exit 0, including 231/231 application tests |

On 28 December 2026 a check was added that certificate dates do not follow the calendar of the Mac's
region. This run used the PR branch after its merge with `dev` (`4a2e126c`), on the same kind of Mac.
The Saudi region was set inside the test. The other suites were not repeated.

| Check on 28 December 2026 | Result |
| --- | --- |
| All status checks after the date change, with PostgreSQL | exit 0: 23 passed, 0 failed |
| The same checks without the date change, with PostgreSQL | exit 1: 22 passed, 1 failed (the new date check) |

Later that day the `Cause:` line was added after a review question. The count stays at 23, because
the new assertions are inside existing checks.

| Check of the `Cause:` line | Result |
| --- | --- |
| All status checks, with PostgreSQL | exit 0: 23 passed, 0 failed |
| The same checks on the code without the `Cause:` line, with PostgreSQL | exit 1: 19 passed, 4 failed (the checks with new assertions) |
| `MacLocalSetup --offline` and `MacLocalNamedProfiles` | exit 0 for both |

## Not verified

- The installed application, the real portal window, real launchd jobs and a real Worker.
- The original failed check on the owner's `confluxor-production` profile. The open portal window
  matches that report but does not prove it was the only cause.
- Why a Worker outlived its launchd job during the 16 December upgrade. Status now reports that
  state and how to recover from it. `stop` still cannot end such a process itself.
- Private files that cannot be read show only a general type and code. The shared credential reader
  hides the reason, and this change does not touch it.
- The suite is registered as `v1-52-mac-local-status`. Its helper file `run-fixture.py`, which gives
  the suite its scratch directory, still needs Mohamed's approval.
- The session initialization gate was not run. No milestone checkpoint was available.
