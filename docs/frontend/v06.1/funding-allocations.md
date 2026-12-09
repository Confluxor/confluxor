# Workspace funding allocations

The installation allocation panel and headless `platform allocation metered|prepaid` commands manage workspace capacity inside an explicitly enrolled global USD account. Each funding instrument has a separate pool and allocation version. The global account's effective ceiling applies before workspace allocations. Provider, member, time-window and other applicable scheduler ceilings continue to apply independently.

Deployment custody opts in through `ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_FILE` and `ORCHESTRIX_MANAGEMENT_FUNDING_ALLOCATIONS_SHA256`. The private, pinned JSON has version 1, the installation deployment GUID and up to two pools. Each pool declares the exact global capacity account GUID, its numeric `ResourceKind` (0 for metered USD or 1 for prepaid USD), and one to 64 workspace GUIDs. An enrolled account is an unwindowed global USD capacity account. Separately activated `installation.finance.allocations.read` and `installation.finance.allocations.manage` grants pair with matching `platform:finance:allocations:read` and `platform:finance:allocations:manage` scopes. Reading or changing workspace data requires `workspace:admin` and current administrator membership for each affected workspace.

`GET /api/v1/configuration/installation/funding/{metered|prepaid}` returns the pool ceiling, allocation version, as-of sample, eligible workspaces and their allocation capacity, consumed amounts and retained holds. Monetary fields are decimal strings in USD with up to six fractional digits. The projection remains bounded and membership and grants are rechecked at delivery.

`POST` on the same route accepts a versioned create, transfer or reversal with an exact operation UUID and expected pool version. Creation provisions the canonical workspace funding account at zero opening consumption; the scheduler checks existing accounts and historical exposure. A transfer moves capacity within the same pool. A reversal restores the previous caps of the latest change while leaving its receipt and account identities intact. The same actor can replay an exact request while authority remains current. Concurrent reservations and allocation changes share the scheduler's transaction lock. A reduction below settled consumption plus held exposure fails, as does a global ceiling reduction below established allocations. Changes are effective on commit and retained across Worker restart. Retained holds still require the existing reconciliation flow.

Headless command arguments after the funding instrument are:

- `create OPERATION VERSION DESTINATION AMOUNT_USD`
- `transfer OPERATION VERSION SOURCE DESTINATION AMOUNT_USD`
- `reverse OPERATION VERSION SOURCE_VERSION`

The operation changes authorization to reserve capacity. External invoices, payment instruments, exchange, grant changes and enrollment edits require independent authority. Existing workspace allowances remain eligible through their existing interface and cannot be silently adopted into a pool.
