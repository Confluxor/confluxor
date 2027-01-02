"""Build Confluxor.app inside an Apple Silicon runtime, so Confluxor opens from Applications, Spotlight and the Dock."""

import plistlib
import shutil
import subprocess

BUNDLE_ID = "io.github.mmeshref.confluxor.app"


def build(source, runtime, scratch, version, env):
    native = source / "deploy/distribution/native"
    contents = runtime / "Confluxor.app/Contents"
    macos, resources = contents / "MacOS", contents / "Resources"
    iconset = scratch / "Confluxor.iconset"
    for directory in (macos, resources, iconset):
        directory.mkdir(parents=True)

    def run(*command):
        subprocess.run([str(part) for part in command], cwd=source, env=env, check=True)

    def compile_swift(name, output):
        run("/usr/bin/swiftc", "-O", "-target", "arm64-apple-macos14.0", "-module-cache-path",
            scratch / "swift-module-cache", native / name, "-o", output)

    compile_swift("LocalLauncher.swift", macos / "Confluxor")
    compile_swift("AppIcon.swift", scratch / "app-icon")
    run(scratch / "app-icon", source / "web/brand/symbol-dark.svg", iconset)
    run("/usr/bin/iconutil", "-c", "icns", iconset, "-o", resources / "Confluxor.icns")
    # The portal runs from inside the bundle, so macOS gives its window the Confluxor name and icon.
    shutil.copy2(runtime / "local-portal", macos / "local-portal")
    with (contents / "Info.plist").open("xb") as stream:
        plistlib.dump({
            "CFBundleIdentifier": BUNDLE_ID, "CFBundleName": "Confluxor", "CFBundleDisplayName": "Confluxor",
            "CFBundleExecutable": "Confluxor", "CFBundleIconFile": "Confluxor", "CFBundlePackageType": "APPL",
            "CFBundleShortVersionString": version.partition("-")[0], "CFBundleVersion": version.partition("-")[0],
            "LSMinimumSystemVersion": "14.0", "LSUIElement": True, "NSHighResolutionCapable": True,
        }, stream)
