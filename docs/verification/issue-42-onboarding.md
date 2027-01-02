# Issue #42: portal onboarding, first part

Local checks on macOS (Apple Silicon), 26 December 2026. No live inference and no spending.
The product code ends at commit `c7b1eb207adffa930a2633dd5991f439df529ac6`.

## Results

| Check | Result | Run on |
|---|---|---|
| Portal unit tests, with coverage | 934 passed, 0 failed (66 files) | `dbead309` |
| Portal type check, lint and build | Passed | `dbead309` |
| `tests/independent/onboarding/PracticeCheck` | 15 passed, 0 failed | `c7b1eb20` |
| `scripts/check-portable.py check` and `tests` | Passed, 25 of 25 | `c7b1eb20` |
| `scripts/postgresql/test_offline.py` | 74 passed | `c7b1eb20` |
| `tests/independent/onboarding/local_portal_setup_check.py` | Passed | `dbead309` |
| `governance/development.py check` against `dev` | No immutable violations | `c7b1eb20` |
| `scripts/verify.sh` | Build passed, persistence 94/94, application 186/231 | `dbead309` |
| `scripts/check-portable-p2.py` | Failed at its first suite | `c7b1eb20` |
| Native window: own folder, refused check then accepted check | Passed, tried by hand | build of `c7b1eb20` |

The 45 application failures in `verify.sh` also occur on a clean checkout of `dev` at
`e9a9f645`, and no failure occurs only on this branch. The first portable P2 suite also
fails to build on clean `dev`, so the remaining P2 suites were not run.
`scripts/verify-milestone-offline.sh` was not run as one command, because it stops at
`verify.sh`.

## Review fixes, 28 December 2026

| Check | Result |
|---|---|
| `tests/independent/onboarding/PracticeCheck` | 20 passed, 0 failed, 0 blocked |
| `MacLocalSetup --offline` and `MacLocalNamedProfiles` | Passed (they did not build before) |
| `ManagedWorkSourceTlsProfileChecks`, `PersonalBuildTransitionChecks`, `PersonalWorkSourcesLaunchEnvironmentChecks` | Build again; not run |

Five new tests failed before the change and pass after it: hand-made files in the engineering
folder survive a failed or interrupted setup, a folder that setup would write over is refused,
and setup asks the same Docker socket that the Build uses. Without a running engine and the
pinned image, the suite reports the 11 tests that need them as blocked and exits with 77.
The suite is now registered for `darwin-arm64` with `git` and `docker`.

The owner approved the practice containment exception on 28 December on condition that it is technically
enforced, documented and not reusable. Four more tests failed before the change and pass after it: setup
writes no general approval, the Worker approves the practice settings only for an isolated offline
practice, mixing both approvals is rejected, and each outward route ends the isolation. `PracticeCheck`:
28 passed, 0 failed, 0 blocked.

Osama Shtayat's review of that change then found that an ordinary clone and some file names were refused
only after setup, and that a catalogue listing a provider route still got the exception. Five more tests
failed before the fix and pass after it. `PracticeCheck`: 33 passed, 0 failed, 0 blocked. A full practice
Build from the portal window was not repeated.

## Shown to fail without the fix

The check of an own folder first ran as root on a writable system. The new test for a
command that the Build container would refuse failed before the fix and passed after it.

## Not run

Browser end-to-end and accessibility suites, the installed-bundle journey, a real provider,
the hosted journeys, and the session initialization gate
(`scripts/initialize-session.py`).

## Protected changes

`tools/ConfluxorHost/ConfluxorHost.cs` (one added line),
`tools/ConfluxorHost/projects/PortableEntryPoint.csproj` (one added file) and new test
files. No existing test was changed.

## Independence and limits

- The practice run is macOS only, like the native window that offers it. No provider
  dependency was added. The original default behaviour is unchanged when the practice run
  is not chosen.
- Decision made without explicit instruction: after a native confirmation the host writes
  fixed offline engineering settings, only for a rehearsal profile that has none.
- `tests/independent/onboarding/` checks are not in the solution. They are registered in
  `scripts/v1-additive-registrations.json` and run with `python3 -I -B scripts/v1_additive.py <id>`.
- The container limits are written in the host and in the Worker; a host test fails if they
  differ. An image that declares volumes is refused at setup, as a Build refuses it.
- A practice setup cannot be edited afterwards.

## Follow-up: form and layout polish

Run on the polish commit on top of the first part, 26 December 2026.

| Check | Result |
|---|---|
| Portal unit tests, with coverage | 944 passed, 0 failed (68 files) |
| Portal type check, lint and build | Passed |
| `tests/independent/onboarding`, both files | Passed |
| `tests/Confluxor.Host.Tests` | Passed |
| `scripts/check-portable.py check` and `tests` | Passed |

`verify.sh` was not rerun: this part changes no .NET project.

With the browser suite repairs merged in, the Playwright suite (Chromium, WebKit and mobile
WebKit, including its accessibility checks) passed 105 of 105, both for the first part and
with the polish. It was run directly, not through `verify-owner-native.sh`. The visual
references changed by the polish were regenerated.

## Follow-up: project setup after a normal start

After a normal start the Worker does not offer project routes, so the portal could not create a project without Local
Setup. The native window now offers "Turn on project setup". After a native confirmation the host stops and starts
the same profile as `local start --engineering-setup` does, then opens the window again. Admission, dispatch and
publication stay disabled. If that start fails, the host starts the installation normally. It is not offered for
rehearsal profiles, diagnostics starts, or starts that already include engineering setup.

Checks on macOS, each seen failing before the change: `project-setup.unit.tsx` (4 cases, 2 failing first),
`ProjectSetupCheck` (7 cases; 3 failing first, then 2 more added after review and failing first), `local_project_setup_check.py` (failed to compile first).

Not run: an installed-package journey with the real window and restart. A later normal start does not keep project
setup; the window offers it again. Spending and compute limits for real providers, and engineering profile files,
still need an operator.

