# Orchestrix portal third-party notices

The browser build incorporates these MIT-licensed packages. Redistribute the matching license texts in the `licenses/` directory with the assembled release.

| Package | Version | License file |
| --- | --- | --- |
| React | 19.3.1 | [react.txt](licenses/react.txt) |
| React DOM | 19.3.1 | [react-dom.txt](licenses/react-dom.txt) |
| React Scheduler | 0.28.0 | [scheduler.txt](licenses/scheduler.txt) |
| TanStack React Query | 5.108.6 | [tanstack-react-query.txt](licenses/tanstack-react-query.txt) |
| TanStack Query Core | 5.108.6 | [tanstack-query-core.txt](licenses/tanstack-query-core.txt) |

The lockfile also contains typing, test, lint and bundler dependencies, including optional platform-specific build tooling. Their metadata is recorded by exact path, integrity and declared license in the [resolved dependency inventory](../../docs/frontend/v06.1/dependency-inventory.json). These tools and the Playwright browser downloads are development inputs, excluded from browser asset redistribution. The registry audit and installed-package signature check passed on the recorded lockfile. Source repository provenance attestations for all packages and full upstream notice contents for development-only transitive packages have not been independently established. V09 must review any of those packages before redistributing them.
