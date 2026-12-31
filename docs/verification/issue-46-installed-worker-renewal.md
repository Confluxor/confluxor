# Issue #46: revocation lists for the installed Worker's renewal

Local checks on macOS (Apple Silicon), 1 January 2027, on `dev` at
`a2cbe442d0477f0d06cbf21971901760a5374eb5` with this change. The profile,
receiver and pins are made up. No launchd job, network request, provider call
or real account.

| Check | Result |
| --- | --- |
| `MacLocalRevocationDownload` before the change | 2 passed, 16 failed |
| `MacLocalRevocationDownload` | 18 passed, 0 failed, 0 skipped |
| `MacLocalSetup --offline` | exit 0 |
| `MacLocalNamedProfiles` | 10 passed, 0 failed |
| `MacLocalEngineering` | 35 passed, 0 failed |
| `OAuthRevocationLists` | 63 passed, 0 failed |
| `PersonalBuildTransitionChecks`, `ManagedWorkSourceTlsProfileChecks`, `PersonalWorkSourcesLaunchEnvironmentChecks` | 12, 5 and 2 passed |
| Five deliberate faults, one at a time | each made `MacLocalRevocationDownload` fail |

The new suite follows the choice from the pinned selection to the content of
the service file and into the Worker's own transport configuration. It is not
in the authorised verification inventory yet.

## Not verified

- Starting the installed Worker through launchd with the choice.
- A renewal with a real account, and reading the real issuers' lists from the
  installed Worker.
- The full verification run.
