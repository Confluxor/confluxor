# Selecting a stock engineering generation

The deployment operator can enroll a finite set of exact stock engineering configurations. An installation administrator can choose among those configurations using the management API or its clients. Selecting a generation records the choice for the next Worker start. The current process reports its loaded version separately. A provider, credential or spending withdrawal still uses the existing authority and revocation mechanisms.

## Enroll a deployment

Configure the existing durable workspace database, management identity, governance deployment UUID and stock engineering catalog. Put each approved stock JSON file in the same deployment-controlled directory under its generation UUID in 32-character lowercase hexadecimal form with a `.json` suffix. Set `ORCHESTRIX_MANAGEMENT_ENGINEERING_FILE` to the absolute path of the default file. Set `ORCHESTRIX_MANAGEMENT_ENGINEERING_GENERATIONS_FILE` to the absolute path of the inventory and `ORCHESTRIX_MANAGEMENT_ENGINEERING_GENERATIONS_SHA256` to the independently approved lowercase SHA-256 of its exact bytes.

The version-1 inventory contains `deployment`, `default` and one to sixteen `generations`. Each entry has a nonempty UUID `id` and a lowercase SHA-256 `revision` of the complete stock configuration's bytes. The optional `previousInventory` pins the preceding inventory digest for deployment-approved transitions. Preserve the selected UUID and digest across inventory transitions. After an event on the new inventory, a process using the former inventory cannot append changes or advertise it as current. Drain and restart instances when changing deployment-owned inputs. The existing single-file deployment remains the default.

Every enrolled configuration goes through the stock catalog and provider registration checks. Generations may change provider/model registrations, qualified gateway routing and fallback grants, agent role assignments, concurrency and bounded author partitioning. They retain the same workspace, source connection, repository, revision, path access, verification, output custody and executable containment. Native routes, gateway instruments, qualification signatures, funding and provider epoch custody continue to use their own authorities. The offline rehearsal profile requires the explicit rehearsal database. The administrator selects a complete approved composition. The API accepts no executable, path, secret, or arbitrary configuration fragment.

### Provider and model configuration

A dedicated Admin and CLI workflow provides qualified model evidence and a typed validation plan before staging an enrolled configuration. It uses the same generation ledger and adds purpose-specific installation authorization. Both stock entry points recheck signed evidence and locally retained scope before a new selection. [Provider and model configuration](../frontend/v06.1/provider-configuration.md)

## Manage selections

| Method | Relative to `/api/v1/platform/engineering/` | Installation operation |
|---|---|---|
| GET | `generations` | `installation.engineering.read` |
| POST | `stage` | `installation.engineering.stage` |
| POST | `activate` | `installation.engineering.activate` |
| POST | `rollback` | `installation.engineering.rollback` |

Every operation requires its client scope `platform:engineering:<action>`. Mutations also require the installation read grant and read scope. A selected grant lease spans the versioned transaction; a separate grant check protects response disclosure. The configuration table and governance outcome are appended in one PostgreSQL transaction.

POST a JSON body with `version` set to 1, an opaque UUID `operation`, integer `expectedVersion`, exact digest `expectedInventory`, integer `sourceVersion`, and `generation`. For staging, supply an approved generation UUID and source version zero. For activation, supply the staged event version and null generation. For rollback, supply a previously activated event version or zero for the approved default, and null generation. Exact retries by the original currently authorized actor return 200; a new event returns 201. A stale version or inventory returns 409. An unapproved generation returns 422. Reads identify deployment or managed ownership, the running generation, the selected generation, recent eligible rollback choices and approved configuration metadata.

The role and provider listings expose configured capabilities. A generation does not grant private workspace disclosure, permission to spend, or independent authority to publish a draft. Restart uses the selected approved bytes to compose the existing stock provider registry and engineering workflow service. A missing or changed approved file, a missing required journal or custody adapter, or an incompatible persisted selection prevents managed startup. Reconcile the deployment and durable selection before restarting. If a response is lost, use the same operation UUID with the same expected version and payload.

Native Worker/PostgreSQL and cross-platform restart evidence must be recorded for the exact integrated revision. Separate managed HTTP, synthetic qualification, and PostgreSQL-WASM SQL checks are available under `tests/independent/engineering-generations/`.
