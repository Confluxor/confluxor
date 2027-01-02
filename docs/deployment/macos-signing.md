# Sign and notarise the macOS release

This is the procedure for #54, first version. It covers Apple Silicon, the only macOS target of V1. The person who holds the Developer ID certificates runs it, on the final accepted revision.

**Not yet run with real certificates.** Signing of the binaries has been tried with an ad-hoc signature. Package signing, submission, stapling and the Gatekeeper assessment have been tested only against stand-ins for Apple's tools.

## What you need

- A clean checkout of the accepted revision on an Apple Silicon Mac, with the build tools from the [setup guide](macos-setup.md#build-the-packages).
- `CONFLUXOR_ENGINEERING_CUSTODY` set to a persistent directory that only you can read. All outputs below stay inside it.
- A **Developer ID Application** identity and a **Developer ID Installer** identity in your keychain. `security find-identity -v` lists them.
- A notarisation keychain profile, for example `confluxor-notary`, created once with `xcrun notarytool store-credentials`.

Keys, passwords and Apple account details stay in the keychain. Do not put them in a file, an issue or a chat.

## 1. Build with signed binaries

```bash
release="$CONFLUXOR_ENGINEERING_CUSTODY/release-1.0.0"
python3 -I -B scripts/distribution/build.py --version 1.0.0 --output "$release/build" \
  --rid osx-arm64 --with-portal --mac-sign-identity "Developer ID Application: NAME (TEAM)"
```

Every Mach-O file gets the hardened runtime and a secure timestamp before the file inventory is written. `Confluxor.app` is signed after the files inside it. Signing later is not possible: the package builder rejects a payload that differs from its inventory.

The .NET programs get one entitlement, `com.apple.security.cs.allow-jit` ([dotnet.entitlements](../../deploy/distribution/native/dotnet.entitlements)); without it they do not start. Library validation stays on, so all binaries must be signed by the same team.

## 2. Build and seal the packages

```bash
for product in cli runtime; do
  python3 -I -B scripts/distribution/installers.py build --format pkg --rid osx-arm64 --product $product \
    --version 1.0.0 --payload "$release/build" --output "$release/packages"
done
python3 -I -B scripts/distribution/installers.py seal --packages "$release/packages" --output "$release/sealed"
```

## 3. Sign the packages

```bash
python3 -I -B scripts/distribution/mac_signing.py sign-packages --packages "$release/packages" \
  --output "$release/apple" --identity "Developer ID Installer: NAME (TEAM)"
```

This writes signed copies to `apple/signed/` and their SHA-256 values to `apple/signed-packages.json`. Nothing has been sent to Apple.

## 4. Approve, then submit

Send the owner both hashes and ask for one approval covering these two files and their submission to Apple. Then keep a copy of the approved manifest and submit:

```bash
cp "$release/apple/signed-packages.json" "$release/approved-packages.json"
python3 -I -B scripts/distribution/mac_signing.py notarize --output "$release/apple" \
  --approved "$release/approved-packages.json" --keychain-profile confluxor-notary
```

The command submits only files whose hash matches the approved one. It records each submission identifier in `apple/submissions/` before waiting. Run the same command again after an interruption or while Apple is still processing: it asks about the recorded submission and does not upload it twice.

When both are accepted it staples copies in `apple/stapled/`, validates them, assesses them with `spctl` and writes their final SHA-256 values to `apple/stapled-packages.json`.

## If Apple rejects a package

Read the reason with `xcrun notarytool log <identifier> --keychain-profile confluxor-notary`. Fix the source, build a new revision into a new directory and ask for a new approval. Never change a signed package.

## 5. After stapling

- Generate the casks from the stapled packages, not earlier ones:
  `python3 -I -B scripts/distribution/installers.py channels homebrew --packages "$release/apple/stapled" --product runtime --version 1.0.0 --base-url <release address> --output "$release/channels-runtime"`, and the same for `cli`.
- On a clean or isolated Apple Silicon Mac, install both stapled packages normally and check first start, upgrade, uninstall and reinstall, with profile and database kept. Do not switch off Gatekeeper or remove quarantine attributes.
- Record the revision, the hashes of the signed and stapled packages, the submission identifiers and the results on #54.

Notarisation alone is not approval to publish.
