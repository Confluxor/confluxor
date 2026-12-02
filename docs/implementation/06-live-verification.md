# Phase 6.2 · Codex smoke-test application

The .NET 10 console tool uses the production Codex provider for health, catalogue, quota and subscription execution. The application is built and the command-line guards are verified offline. Live health, discovery and execution remain unverified.

## Commands

From the repository root, build the tool first. With no arguments, it prints usage and exits 0 without starting Codex.

```bash
dotnet build tools/CodexSmokeTest/CodexSmokeTest.csproj --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet tools/CodexSmokeTest/bin/Debug/net10.0/CodexSmokeTest.dll
```

The live commands use a trusted Codex CLI on PATH. Use a CLI environment with ChatGPT subscription sign-in and external tools disabled. Run `discover` to select a model and effort from the same catalogue before authorising the execution command. Replace the placeholder values in the last command.

```bash
dotnet tools/CodexSmokeTest/bin/Debug/net10.0/CodexSmokeTest.dll health
dotnet tools/CodexSmokeTest/bin/Debug/net10.0/CodexSmokeTest.dll discover
dotnet tools/CodexSmokeTest/bin/Debug/net10.0/CodexSmokeTest.dll execute --model MODEL --effort EFFORT --allow-subscription-inference
```

- `health` calls `CheckHealthAsync` and reports a sanitised health status and smoke-test exit code.
- `discover` reports model slugs, supported reasoning efforts and service tiers. Quota output shows remaining percentages, reset timestamps, ordinary usage eligibility and spend-control status when reported. Additional rate-limit buckets are numbered to omit their provider identifiers.
- `execute` validates the model and effort against the live catalogue and reads subscription quota before inference. It reports the adapter's status, process exit code, duration, available token counters, response match and quota snapshots. Success requires the adapter to succeed, the trimmed response to equal `ORCHESTRATOR_READY`, and a successful quota read after execution.

The smoke-test exit code is 0 for success or usage with no arguments, 1 for a provider or smoke-test failure, and 2 for invalid arguments. The Codex subprocess exit code is reported separately when available.

## Safety boundaries and acceptance criteria

- Missing `--allow-subscription-inference` or an incomplete or invalid argument list is rejected before the provider connection. Unsupported model and effort combinations are rejected before inference.
- Execution requires ordinary usage eligibility to be explicitly allowed and the main primary window to be present. It rejects any reported primary or secondary window at or above 95% used, any negative usage percentage, and any reported reached spend control, including in additional buckets. Missing secondary windows and spend-control flags are reported as unavailable or unknown. This quota preflight is not an atomic guarantee against additional Codex credit consumption. Account activity and provider-side enforcement can change between the quota read and the inference request.
- Execution uses an empty temporary directory, the adapter's read-only sandbox and default service tier, and a 120-second adapter deadline. The deadline covers the adapter login check and inference. Subprocess cleanup and quota requests have their own timeouts. The tool makes one execution attempt with no automatic retry, paid API fallback or reset-credit redemption.
- The fixed prompt is `Do not use tools or execute commands.` followed by a newline and `Reply with exactly ORCHESTRATOR_READY.` The tool supplies no external tools. The production adapter disables hooks, plugins and apps, but exposes no control to suppress all host-configured MCP servers or certify that an agent made no tool calls. Use an environment with external tools disabled for live acceptance. [Codex configuration reference](https://learn.chatgpt.com/docs/config-file/config-reference)
- Terminal output omits raw protocol data, exception details, account and session identifiers, reset-credit identifiers, authentication information and the raw model response.
- Subscription quota is reported as percentages and reset times. The Codex usage-credit delta is the reported balance after minus the balance before when both are finite and available as numeric values. It is an account observation and can include concurrent activity. The provider supplies no monetary cost for this run, so the monetary cost field is unavailable.

## Offline verification

The build above exited 0 with no errors using .NET SDK 10.0.404. The solution build and `bash scripts/verify.sh` both exited 0, with 24/24 offline tests passing. The builds reported `NU1900` because the NuGet vulnerability feed was unreachable. NuGet auditing stayed enabled.

```bash
bash scripts/verify.sh
```

Run the following block in Bash after building. Both checks passed. No arguments returned 0 and printed usage. The execute command without authorisation returned 2 and explained the flag requirement. The fake executable's marker was absent after both invocations.

```bash
(
  set -eu
  dotnet_path=$(command -v dotnet)
  smoke=tools/CodexSmokeTest/bin/Debug/net10.0/CodexSmokeTest.dll
  probe=$(mktemp -d)
  trap 'if [[ -e "$probe/invoked" ]]; then unlink "$probe/invoked"; fi; unlink "$probe/codex"; rmdir "$probe"' EXIT
  cat > "$probe/codex" <<'EOF'
#!/bin/sh
printf 'invoked\n' > "$CODEX_SMOKE_MARKER"
exit 99
EOF
  chmod +x "$probe/codex"
  export CODEX_SMOKE_MARKER="$probe/invoked"
  usage=$(PATH="$probe" "$dotnet_path" "$smoke")
  printf '%s\n' "$usage"
  [[ "$usage" == *"Usage:"* && ! -e "$CODEX_SMOKE_MARKER" ]]
  status=0
  rejected=$(PATH="$probe" "$dotnet_path" "$smoke" execute --model example --effort low 2>&1) || status=$?
  printf '%s\n' "$rejected"
  [[ "$status" -eq 2 && "$rejected" == *"requires --allow-subscription-inference."* && ! -e "$CODEX_SMOKE_MARKER" ]]
  printf 'Offline CLI checks passed (2/2).\n'
)
```
