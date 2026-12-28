#!/bin/sh
# Build a private CLI verification image from tracked inputs and a cached SDK.
set -eu
umask 077

if [ "$#" -ne 3 ] || [ "${1#/}" = "$1" ]; then
    echo "Usage: prepare-cli-verifier.sh ABSOLUTE_NEW_PRIVATE_DIRECTORY SDK_IMAGE_AT_SHA256 PYTHON_IMAGE_AT_SHA256" >&2
    exit 2
fi
output=$1
sdk=$2
python_image=$3
if ! printf '%s\n' "$sdk" | grep -Eq '^mcr\.microsoft\.com/dotnet/sdk@sha256:[a-f0-9]{64}$'; then
    echo "Select a cached official .NET SDK image by digest." >&2
    exit 2
fi
if ! printf '%s\n' "$python_image" | grep -Eq '^mcr\.microsoft\.com/playwright@sha256:[a-f0-9]{64}$'; then
    echo "Select a cached Playwright verification image by digest." >&2
    exit 2
fi
root=$(git rev-parse --show-toplevel)
revision=$(git -C "$root" rev-parse HEAD)
docker image inspect "$sdk" >/dev/null
docker image inspect "$python_image" >/dev/null
mkdir -m 700 "$output"
mkdir -m 700 "$output/baseline"
git -C "$root" archive --output="$output/baseline.tar" "$revision" \
    global.json Directory.Build.targets NOTICE \
    tools/ConfluxorCli tools/WorkspaceSignIn/PublicClientSignIn.cs \
    src/Confluxor.Persistence.PostgreSql/PostgreSqlMountedCredential.cs
tar -xf "$output/baseline.tar" -C "$output/baseline"

cat > "$output/verify-cli" <<'EOF'
#!/bin/sh
set -eu
# .NET named mutexes use /tmp even when TMPDIR is set. The image aliases
# /tmp to a private directory on the existing size-bounded workspace tmpfs.
# No additional mount or writable root filesystem is required.
mkdir -m 700 /workspace/.dotnet-tmp
chmod 1777 /workspace/.dotnet-tmp
# Copy pinned build inputs, then overlay the candidate archive held in tmpfs.
mkdir /workspace/.verification
cp -R /opt/confluxor-baseline/. /workspace/.verification/
for path in /workspace/*; do
    [ -e "$path" ] || continue
    cp -R "$path" /workspace/.verification/
done
cd /workspace/.verification
dotnet build tools/ConfluxorCli/ConfluxorCli.csproj -c Release --nologo \
    --disable-build-servers -p:UseSharedCompilation=false -p:NuGetAudit=false \
    -p:RestoreSources=/opt/offline-packages -m:1
EOF

printf 'FROM %s AS sdk\nFROM %s\n' "$sdk" "$python_image" > "$output/Dockerfile"
cat >> "$output/Dockerfile" <<'EOF'
COPY --from=sdk /usr/share/dotnet /usr/share/dotnet
ENV PATH=/usr/share/dotnet:$PATH DOTNET_ROOT=/usr/share/dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_PROCESSOR_COUNT=1
RUN mkdir /opt/offline-packages && rm -rf /tmp && ln -s /workspace/.dotnet-tmp /tmp
COPY --chmod=755 verify-cli /opt/verify-cli
COPY baseline/ /opt/confluxor-baseline/
RUN chmod -R a+rX /opt/confluxor-baseline
EOF
printf '%s\n' "$revision" > "$output/revision.txt"
docker build --pull=false --network=none \
    --label "org.opencontainers.image.revision=$revision" \
    --iidfile "$output/image-id.txt" -f "$output/Dockerfile" "$output"
docker image inspect --format '{{.Id}} {{if .Config}}{{with index .Config "Volumes"}}{{len .}}{{else}}0{{end}}{{end}}' \
    "$(cat "$output/image-id.txt")"
