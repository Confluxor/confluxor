"""The macOS local portal window has the standard app, Edit and Window menus, and Quit removes the temporary rules directory.

It compiles deploy/distribution/native/LocalPortal.swift with the packaging swiftc target, replacing only the final
entry block with a probe. The probe starts the real application delegate against an unused loopback port and a
throwaway certificate, lists the main menu and then asks the application to quit. No installation, profile or
keychain is touched. Needs a macOS login session.
Usage: portal_menu_check.py
"""
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import unittest

PROBE = r"""
MainActor.assumeIsolated {
    let arguments = CommandLine.arguments
    let der = FileManager.default.contents(atPath: arguments[1])!
    let app = NSApplication.shared
    let portal = Portal(origin: try! LoopbackOrigin("https://127.0.0.1:\(arguments[2])/"),
                        anchor: SecCertificateCreateWithData(nil, der as CFData)!,
                        rulesDirectory: URL(fileURLWithPath: arguments[3]), anchorPath: "", profileName: nil)
    app.setActivationPolicy(.prohibited)
    app.delegate = portal
    DispatchQueue.main.async {
        MainActor.assumeIsolated {
            for top in NSApp.mainMenu?.items ?? [] {
                for item in top.submenu?.items ?? [] where !item.isSeparatorItem {
                    var keys = ""
                    if !item.keyEquivalent.isEmpty {
                        let flags = item.keyEquivalentModifierMask
                        if flags.contains(.option) { keys += "option+" }
                        if flags.contains(.shift) { keys += "shift+" }
                        if flags.contains(.command) { keys += "command+" }
                        keys += item.keyEquivalent
                    }
                    let action = item.action.map(NSStringFromSelector) ?? ""
                    print("item|\(top.submenu!.title)|\(item.title)|\(action)|\(keys)")
                }
            }
            fflush(stdout)
            NSApp.terminate(nil)
        }
    }
    app.run()
}
"""

EXPECTED = [
    "Confluxor|About Confluxor|orderFrontStandardAboutPanel:|",
    "Confluxor|Hide Confluxor|hide:|command+h",
    "Confluxor|Hide Others|hideOtherApplications:|option+command+h",
    "Confluxor|Show All|unhideAllApplications:|",
    "Confluxor|Quit Confluxor|terminate:|command+q",
    "Edit|Undo|undo:|command+z",
    "Edit|Redo|redo:|shift+command+z",
    "Edit|Cut|cut:|command+x",
    "Edit|Copy|copy:|command+c",
    "Edit|Paste|paste:|command+v",
    "Edit|Select All|selectAll:|command+a",
    "Window|Minimize|performMiniaturize:|command+m",
    "Window|Zoom|performZoom:|",
    "Window|Close|performClose:|command+w",
    "Window|Bring All to Front|arrangeInFront:|",
]

SOURCE = Path(__file__).resolve().parents[3] / "deploy/distribution/native/LocalPortal.swift"
ENTRY = "\nMainActor.assumeIsolated {"


@unittest.skipUnless(sys.platform == "darwin", "the macOS local portal can only be compiled on macOS")
class PortalMenu(unittest.TestCase):
    def test_standard_menus_and_quit(self):
        source = SOURCE.read_text(encoding="utf-8")
        self.assertEqual(1, source.count(ENTRY))
        with tempfile.TemporaryDirectory() as temporary:
            work = Path(temporary).resolve()
            (work / "main.swift").write_text(source.split(ENTRY)[0] + PROBE, encoding="utf-8")
            built = subprocess.run(["/usr/bin/swiftc", "-target", "arm64-apple-macos14.0", "-module-cache-path",
                                    str(work / "cache"), str(work / "main.swift"), "-o", str(work / "probe")],
                                   capture_output=True, text=True, timeout=600)
            self.assertEqual(0, built.returncode, built.stderr[-3000:])
            subprocess.run(["/usr/bin/openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj",
                            "/CN=portal-menu-probe", "-keyout", str(work / "key.pem"), "-outform", "DER", "-out",
                            str(work / "anchor.der")], check=True, capture_output=True, timeout=120)
            (work / "rules").mkdir()
            with socket.socket() as unused:
                unused.bind(("127.0.0.1", 0))
                port = unused.getsockname()[1]
            ran = subprocess.run([str(work / "probe"), str(work / "anchor.der"), str(port), str(work / "rules")],
                                 capture_output=True, text=True, timeout=120)
            items = [line.removeprefix("item|") for line in ran.stdout.splitlines() if line.startswith("item|")]
            self.assertEqual([], [entry for entry in EXPECTED if entry not in items], "missing menu items")
            self.assertEqual(0, ran.returncode, ran.stderr[-500:])
            self.assertFalse((work / "rules").exists(), "Quit left the temporary rules directory behind")


if __name__ == "__main__":
    os.umask(0o077)
    unittest.main()
