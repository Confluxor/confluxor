# Configuration

## Target precedence and enforcement

Target composition resolves preferences from lowest to highest precedence in this order. The product does not yet implement this profile resolver.

1. Product defaults supply baseline preferences.
2. An explicitly selected deployment profile sets host, database, provider and routing preferences.
3. User configuration overrides profile preferences where permitted.
4. Documented environment overrides replace the corresponding user preferences.
5. Task preferences refine the request within the deployment's authorised choices.

Secret configuration is a separate purpose-scoped channel. The configured backend resolves each required credential independently of preference precedence. A missing credential makes the selected provider unavailable or denies the operation. It grants no authority for fallback or spending. Trusted composition builds the registry and platform adapters from validated effective configuration. Mandatory policy applies independently at selection and dispatch. Required capabilities, data-sharing authorisation, availability, budgets, quotas and operator restrictions constrain every preference.

Target strategies include subscription-first as the intended default, local-first, cost-optimised, quality-optimised, latency-optimised, privacy-first, cloud-only, offline-only, explicit provider selection and custom weighted preferences. Configuration establishes the permitted choices. Task preferences can only select within those choices.

[Original default profile](deployment/default-profile.md) · [Provider composition](architecture/providers.md) · [Platform adapters](architecture/platform-portability.md)

## Worker and provider enablement

[Worker settings](../src/Orchestrix.Worker/appsettings.json) configure .NET host logging. The heartbeat worker has no database, provider or scheduling composition. [config/providers.json](../config/providers.json) is a scaffold with `maxConcurrentJobs: 2`, zero daily and monthly paid caps and disabled Codex, OpenAI and Bedrock entries with unset models. Edits to that file have no runtime effect.

A library caller registers provider capabilities and an explicit enablement flag with the [provider registry](../src/Orchestrix.Core/ProviderRegistry.cs). The coordinator requires a selected enabled provider and a compatible execution mode. Its optional persistence dependency requires a stable non-empty invocation UUID and a previously registered task.

## Execution and spending

| Contract | Defaults and enforcement |
| --- | --- |
| `ExecutionAuthorisation` | No allowed modes or task access grants by default. A workspace root limits exact read and write grants. The working directory must be within the effective workspace boundary, where specified, and the runtime must be able to enforce the scope. |
| `SpendingAuthorisation` | `SubscriptionInference`, `AdditionalUsageCredits`, `MonetaryApiSpending`, `PaidFallback`, `FastTier` and `PriorityTier` default to false. A monetary evaluation needs an explicit ceiling and known cost. The coordinator denies monetary dispatch pending atomic enforcement. |
| `BudgetPolicy` | Subscription reserve 5%, maximum quota evidence age 60 seconds, spend-control status required, secondary window optional and maximum attempts 1. Optional duration, token and credit ceilings are caller supplied. |
| Credit controls | `RequireNoUsageCreditConsumption` requests confirmed prevention. Codex cannot establish it. Account credit use, quota-reset redemption and monetary API credits are distinct. The budget engine rejects redemption even with a grant. |
| Execution modes | `PureInference` for native tool-free calls and `AgentExecution` for managed agents and delegated runtimes. Codex supports delegated `AgentExecution` only. |

See [execution policy](implementation/07.3-execution-policy.md), [budget policy](implementation/07.4-budget-policy.md) and the [Core contracts](../src/Orchestrix.Core/BudgetContracts.cs).

## Codex

[CodexOptions](../src/Orchestrix.Providers.Codex/CodexOptions.cs) defaults to the `codex` executable on PATH. A trusted absolute path may be supplied by the caller. Discovery requests time out after 30 seconds, agent execution after 10 minutes and shutdown after 3 seconds by default. An execution request may set its own execution timeout. The coordinated smoke CLI uses 120 seconds for execution and a 210-second coordination deadline. Callers should use an existing working directory and a supported model and reasoning effort from discovery. The adapter uses the default service tier and requests disabled fast and ultrafast modes. [Provider reference](providers/codex.md)

For operator-authorised live discovery, sign in through the Codex CLI using ChatGPT and keep its authentication state outside the checkout.

```bash
codex login
codex login status
```

Auth and quota discovery can expose account data. Keep command output private and use sanitised summaries for evidence.

## PostgreSQL

[PostgreSqlConnectionOptions](../src/Orchestrix.Persistence.PostgreSql/PostgreSqlConnectionOptions.cs) binds each purpose to a specific database and login. [PostgreSqlConnectionSource](../src/Orchestrix.Persistence.PostgreSql/PostgreSqlConnectionSource.cs) owns one reusable Npgsql pool per configured purpose.

| Purpose | Database | Login | Default max pool | Role limit |
| --- | --- | --- | ---: | ---: |
| `ProductionRuntime` | `engineering_orchestrator` | `orchestrator_app` | 10 | 20 |
| `ProductionMigration` | `engineering_orchestrator` | `orchestrator_migrator` | 1 | 3 |
| `TestRuntime` | `engineering_orchestrator_test` | `orchestrator_test` | 5 | 10 |
| `TestMigration` | `engineering_orchestrator_test` | `orchestrator_test_migrator` | 1 | 3 |

Host defaults to `localhost`, port to `5432`, connection timeout to 5 seconds, command timeout to 30 seconds and minimum pool size to 0. The library requires explicit `VerifyFull` or `DisableOnLoopback` and SCRAM-SHA-256. `VerifyFull` checks the server certificate and hostname. `DisableOnLoopback` requires a loopback address and maps `localhost` to `127.0.0.1`. The migrator uses the loopback profile. The operator runbook covers the local deployment. Portable credential selection and remote deployment automation are planned. Remote PostgreSQL requires appropriate authentication and verified TLS. Preserve the separate test and production connection purposes. [Platform portability](architecture/platform-portability.md#postgresql-deployment-boundary) [Database security](architecture/database-security.md)

The application supplies the password to the pool separately. Migration and verification use dedicated logins. Migration CLI stdin is redirected, with a 15-second credential read limit and exactly 64 ASCII hexadecimal characters followed by EOF or a line ending. There is no worker credential reader. The provisioning script uses the private Swift Keychain helper. The security verifier can use `--credential-backend swift` (default) or `native`. The milestone harness requires `native`. Interactive native retrieval is live verified. [Credential runbook](../scripts/postgresql/README.md#native-keychain-retrieval)

## Configuration and composition diagram

**Target composition.** The original defaults are replaceable preferences. Effective configuration determines which implementations are available to Core. Task preferences refine eligible options. Mandatory security, capability, disclosure, quota, budget and operator gates govern execution. Missing credentials confer no fallback or spending authority. [Precedence and routing strategies](configuration.md#target-precedence-and-enforcement) · [Original default profile](deployment/default-profile.md)

```mermaid
flowchart TB
    DEFAULT["P · Product defaults and original reference profile"] --> OVERRIDE["P · Selected deployment profile and user overrides"]
    OVERRIDE --> ENV["P · Explicit environment overrides"]
    ENV --> EFFECTIVE["P · Validated effective configuration"]
    EFFECTIVE --> COMPOSE["P · Trusted composition root"]
    COMPOSE --> REG["I · Provider registry"]
    COMPOSE --> HOST["P · Platform adapters"]
    HOST --> SECRET["X · Explicit purpose-bound secret backend"]
    REG --> CORE["I · Provider-independent orchestration core"]
    HOST -->|"Capabilities and infrastructure contracts"| CORE
    TASK["X · Task preferences and caller grants"] --> CORE
    CORE --> POLICY["I · Mandatory security and budget gates"]
    POLICY -->|"Eligible and authorised"| EXEC["I · Single eligible dispatch"]
    POLICY -->|"Evidence or authority missing"| STOP["I · Hold dispatch"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class REG,CORE,POLICY,EXEC,STOP implemented
    class DEFAULT,OVERRIDE,ENV,EFFECTIVE,COMPOSE,HOST planned
    class SECRET,TASK external
```

## Configuration examples

The current [provider configuration scaffold](../config/providers.json) contains disabled entries, unset models and zero paid caps. This is an excerpt. The worker does not read this file. Trusted library composition supplies actual registry enablement, policy and budget settings.

```json
{
  "maxConcurrentJobs": 2,
  "paidDailyCapUsd": 0,
  "paidMonthlyCapUsd": 0,
  "providers": {
    "codex": { "enabled": false, "authentication": "chatgpt", "model": null }
  }
}
```

[Worker settings](../src/Orchestrix.Worker/appsettings.json) configure host logging. The default file contains the following values.

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.Hosting.Lifetime": "Information"
    }
  }
}
```
