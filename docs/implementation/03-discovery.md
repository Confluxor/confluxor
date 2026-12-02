# Phase 3 · Live discovery probe

[CodexProbe](../../tools/CodexProbe/Program.cs) was built to discover the installed app-server contract over stdio. Historical tests verified the `initialize` request and `initialized` notification, followed by `model/list` and `account/rateLimits/read`. The probe retrieved the live model catalogue, subscription quota and credit data.

The probe dumps live responses to the console and to the ignored `diagnostics/` directory. Its source is useful for reproducing the protocol in a controlled session. Keep raw output private and use synthetic samples in documentation and tests. Default verification uses the offline harness and skips the live probe.

Weekly subscription allowance, Codex usage credits, quota-reset grants and monetary API credit are distinct resources. The observations do not establish a fixed weekly token allowance. See [quota and cost accounting](../adr/0004-quota-and-cost-accounting.md).
