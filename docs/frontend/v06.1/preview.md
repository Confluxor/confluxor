# Loopback preview with deterministic fixtures

Run from the clean verification checkout. This starts the production frontend assets with a disposable synthetic management API and identity fixture on HTTPS loopback. It requires Node 24 or 26, npm and OpenSSL. The preview uses no real provider credentials, inference or AWS infrastructure. Values and effects are fixture data held in the preview process.

```sh
cd frontend/portal
npm ci --ignore-scripts
npm run build
FRONTEND_FIXTURE_LOGIN=admin FRONTEND_FIXTURE_PORT=4187 node tools/synthetic-server.mjs
```

Open [Admin settings](https://127.0.0.1:4187/console/admin/00000000-0000-0000-0000-000000000001/setup), select **Sign in**, and use **User mode** to inspect the same identity's personal workspace. Both modes can use the same preview session. The preview uses a fresh self-signed loopback certificate and may show the browser's certificate prompt. It does not change host trust configuration. Stop the preview with Ctrl+C to close the listener and remove temporary TLS files.

For an engineer-only preview stop the first preview and use `FRONTEND_FIXTURE_LOGIN=engineer` with the same command. Open the [User overview](https://127.0.0.1:4187/console/user/00000000-0000-0000-0000-000000000001/overview). Run the [native acceptance procedure](verification.md) for evidence from automated browser and real Worker workloads.
