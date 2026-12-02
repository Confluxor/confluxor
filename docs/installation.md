# Installation

## Apple Silicon macOS

Automatic installation targets native Apple Silicon macOS. Run the bootstrap in an existing checkout:

```bash
bash scripts/bootstrap.sh
```

Invoking the script through Bash also works when a downloaded file lacks its executable bit. If Homebrew is missing and Apple Command Line Tools are unavailable, run `xcode-select --install`, complete the Apple dialog and rerun bootstrap. The script uses the official Homebrew installer when needed. Package installation can require network access or user interaction.

Bootstrap checks Homebrew, Git, jq, Codex, .NET 10.0 selection and PostgreSQL 17 client tools. It reuses working dependencies and installs missing packages with Homebrew. It leaves source, project, repository and shell configuration files alone. AWS CLI, paid provider configuration and local inference are optional. PostgreSQL installation can initialise Homebrew’s default cluster. Starting the service and configuring databases are separate operations.

For a keg-only package, add the applicable paths to your zsh login configuration. Keep an existing working .NET or PostgreSQL installation on PATH if it already passes verification. Preserve any other PATH entries.

```bash
eval "$(/opt/homebrew/bin/brew shellenv)"
export PATH="$(brew --prefix)/opt/postgresql@17/bin:$PATH"
# Add this only if using the keg-only dotnet@10 formula.
export PATH="$(brew --prefix)/opt/dotnet@10/bin:$PATH"
export DOTNET_ROOT="$(brew --prefix)/opt/dotnet@10/libexec"
```

Bootstrap checks a fresh login and interactive zsh starting from the macOS system PATH. Open a new Terminal tab, return to the checkout and rerun bootstrap after correcting PATH. The checkout selects the latest installed stable .NET 10.0 feature band and patch at or above `10.0.100` through [global.json](../global.json). Other SDKs may coexist. The original `dotnet-sdk@10` cask resolved Phase 1's version issue. The new bootstrap uses `dotnet@10` because the cask can pull the unversioned SDK as a dependency.

To exercise the full local environment with Homebrew PostgreSQL, start its service when ready:

```bash
brew services start postgresql@17
bash scripts/doctor.sh
```

The doctor probes TCP readiness on `127.0.0.1:5432`. It can cause a connection-attempt entry in the PostgreSQL server log. Database startup is optional for offline solution verification.

## Other hosts

On another OS or architecture, install a stable .NET 10.0 SDK using Microsoft’s instructions and run `bash scripts/verify.sh` from a Bash-capable environment. Cross-platform automated installation and verification remain pending.

[Homebrew installation](https://docs.brew.sh/Installation), [Homebrew .NET 10 formula](https://formulae.brew.sh/formula/dotnet@10), [Homebrew .NET 10 cask](https://formulae.brew.sh/cask/dotnet-sdk%4010), [Homebrew PostgreSQL 17 formula](https://formulae.brew.sh/formula/postgresql%4017), [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0), and [SDK selection](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json).
