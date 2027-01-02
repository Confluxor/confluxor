#!/usr/bin/env bash
# Final, read-only acceptance on the Darwin ARM64 visual reference platform.
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ "$(uname -s)/$(uname -m)" != Darwin/arm64 ]]; then
  echo "Final visual qualification requires the reference Darwin ARM64 runner." >&2
  exit 1
fi
if [[ -n "$(git status --porcelain)" ]]; then
  echo "Commit the reviewed candidate, including its reviewed visual references, before qualification." >&2
  exit 1
fi
revision=$(git rev-parse HEAD)
umask 077
tools_dir=$(mktemp -d "${TMPDIR:-/tmp}/orchestrix-qualification.XXXXXXXX")
trap 'rm -rf "$tools_dir"' EXIT
export CHECKPOINT_DISABLE=1
export PATH="$tools_dir:$PATH"

# Use the installed pinned tools when available. Otherwise load verified binaries
# in this run's private temporary directory, without changing the host installation.
if ! command -v terraform >/dev/null || ! terraform version -json | python3 -c 'import json,sys;sys.exit(json.load(sys.stdin)["terraform_version"] != "1.13.5")'; then
  curl -fsSL --proto '=https' --proto-redir '=https' \
    https://releases.hashicorp.com/terraform/1.13.5/terraform_1.13.5_darwin_arm64.zip -o "$tools_dir/terraform.zip"
  (cd "$tools_dir" && echo "1bf942231235e7e1a4c38c6d7b820e54f526ac487f87d19f0c4a425c6ddb62cb  terraform.zip" | shasum -a 256 -c - && unzip -q terraform.zip terraform)
fi
if ! command -v trivy >/dev/null || ! trivy --version | grep -Fxq 'Version: 0.77.0'; then
  curl -fsSL --proto '=https' --proto-redir '=https' \
    https://github.com/aquasecurity/trivy/releases/download/v0.77.0/trivy_0.77.0_macOS-ARM64.tar.gz -o "$tools_dir/trivy.tgz"
  (cd "$tools_dir" && echo "83a0ed9b360e31c07b9bdfed3dadea01136f83fbe3b7f6f57112b2aa033783c5  trivy.tgz" | shasum -a 256 -c - && tar -xzf trivy.tgz trivy)
fi
if ! command -v actionlint >/dev/null || ! actionlint -version | head -1 | grep -Fxq '1.7.12'; then
  curl -fsSL --proto '=https' --proto-redir '=https' \
    https://github.com/rhysd/actionlint/releases/download/v1.7.12/actionlint_1.7.12_darwin_arm64.tar.gz -o "$tools_dir/actionlint.tgz"
  (cd "$tools_dir" && echo "aba9ced2dee8d27fecca3dc7feb1a7f9a52caefa1eb46f3271ea66b6e0e6953f  actionlint.tgz" | shasum -a 256 -c - && tar -xzf actionlint.tgz actionlint)
fi
for workflow in qualify publish delivery native-review; do
  template="../.github/workflows/website-${workflow}.yml"
  if [[ -f "$template.disabled" ]]; then
    test ! -f "$template"
    template="$template.disabled"
  fi
  actionlint "$template"
done
shasum -a 256 -c tests/visual/qualified-6687fd8.sha256
python3 -m venv "$tools_dir/venv"
"$tools_dir/venv/bin/python" -m pip install --disable-pip-version-check --require-hashes --only-binary=:all: -r infra/tools/requirements.txt
mkdir -p .reports/prelaunch
"$tools_dir/venv/bin/python" -B infra/verify.py "$@" 2>&1 | tee .reports/prelaunch/infra-final.log
npm run verify:native
python3 -B scripts/visual-record.py verify
ORCHESTRIX_PUBLICATION=public-prelaunch node --input-type=module -e 'import { checkOutput } from "./scripts/check-output.mjs"; checkOutput(".reports/prelaunch/public-dist")'
python3 -B deployment/artifact.py .reports/prelaunch/public-dist "$revision" .reports/prelaunch/final-envelope
(cd .reports/prelaunch/final-envelope && shasum -a 256 -c SHA256SUMS)
test "$(git rev-parse HEAD)" = "$revision"
test -z "$(git status --porcelain)"
echo "Complete native acceptance passed for $revision."
