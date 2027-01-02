#!/usr/bin/env python3
"""The native portal's setup inputs: launch arguments, the folder listing and the request it hands to the host."""
import pathlib
import subprocess
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[3]
SOURCE = ROOT / "deploy/distribution/native/LocalPortal.swift"
ENTRY = "MainActor.assumeIsolated {"

CASES = r'''
private func expect(_ condition: Bool, _ what: String) {
    if !condition { print("FAIL " + what); exit(1) }
}

private let launch = portalArguments(["portal", "https://127.0.0.1:1/", "/ca.pem", "trial",
    "--sample", "{\"a\":1}", "--setup-error", "why", "--draft", "{}", "--no-apply", "--practice"])
expect(launch.values == ["portal", "https://127.0.0.1:1/", "/ca.pem", "trial"], "positional arguments")
expect(launch.practice && launch.options == ["--sample": "{\"a\":1}", "--setup-error": "why", "--draft": "{}"], "options")
private let plain = portalArguments(["portal", "https://127.0.0.1:1/", "/ca.pem"])
expect(plain.values.count == 3 && !plain.practice && plain.options.isEmpty, "no options")
expect(launch.applyOff && !plain.applyOff, "apply flag")

private let root = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
expect(codeFiles(root) == ["src/a.py", "src/deep/b.ts"], "code files: \(codeFiles(root))")

private let ids = ["workspace": "30000000-0000-0000-0000-00000000000A", "project": "30000000-0000-0000-0000-00000000000B"]
private let sample = practiceRequestLine(ids, folder: nil, files: [])
expect(sample?.line == "practice 30000000-0000-0000-0000-00000000000a 30000000-0000-0000-0000-00000000000b" && sample?.check == nil, "sample line")

private func own(_ write: [String], _ folder: URL?) -> (line: String, check: String?)? {
    var body: [String: Any] = ids
    body["write"] = write
    body["check"] = "make test"
    body["image"] = ""
    return practiceRequestLine(body, folder: folder, files: ["src/a.py"])
}
private let chosen = own(["src/a.py"], root)
expect(chosen?.check == "make test" && chosen?.line.hasPrefix("practice-own ") == true, "own line")
private let data = Data(base64Encoded: String(chosen!.line.dropFirst("practice-own ".count)))!
private let value = try! JSONSerialization.jsonObject(with: data) as! [String: Any]
expect(value["folder"] as? String == root.path && value["write"] as? [String] == ["src/a.py"], "the window supplies the folder")
expect(own(["src/other.py"], root) == nil, "a file the window did not list")
expect(own([], root) == nil, "no chosen file")
expect(own(["src/a.py"], nil) == nil, "no folder chosen in this window")
var named: [String: Any] = ids
named["folder"] = "/etc"
expect(practiceRequestLine(named, folder: nil, files: []) == nil, "the page cannot name a folder")
expect(practiceRequestLine(["workspace": "x", "project": "y"], folder: nil, files: []) == nil, "identifiers")
private let install = root.deletingLastPathComponent()
expect(dockIcon(beside: root) == nil, "no icon without the console assets")
private let icon = dockIcon(beside: install)
expect(icon?.size == NSSize(width: 512, height: 512), "icon size")
private let pixels = icon.flatMap { $0.tiffRepresentation }.flatMap(NSBitmapImageRep.init(data:))
private let ground = pixels?.colorAt(x: pixels!.pixelsWide / 2, y: pixels!.pixelsHigh / 6)?.usingColorSpace(.sRGB)
expect(ground != nil && ground!.alphaComponent > 0.9 && ground!.blueComponent < 0.3, "the mark sits on the dark ground")
print("PASS")
'''


@unittest.skipUnless(sys.platform == "darwin", "the native portal is built on macOS")
class LocalPortalSetup(unittest.TestCase):
    def test_setup_inputs(self):
        source = SOURCE.read_text(encoding="utf-8")
        self.assertEqual(1, source.count(ENTRY))
        with tempfile.TemporaryDirectory() as temporary:
            base = pathlib.Path(temporary).resolve()
            for name in ("src/a.py", "src/deep/b.ts", "src/readme.md", "src/.hidden.py",
                         "src/node_modules/c.js", "tests/d.py"):
                path = base / "code" / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("x\n", encoding="utf-8")
            mark = base / "console/assets/symbol-dark-abc.svg"
            mark.parent.mkdir(parents=True)
            mark.write_bytes((ROOT / "web/brand/symbol-dark.svg").read_bytes())
            harness = base / "main.swift"
            harness.write_text(source[:source.index(ENTRY)] + CASES, encoding="utf-8")
            built = subprocess.run(["swiftc", str(harness), "-o", str(base / "cases")], capture_output=True, text=True)
            self.assertEqual(0, built.returncode, built.stderr[-3000:])
            ran = subprocess.run([str(base / "cases"), str(base / "code")], capture_output=True, text=True)
            self.assertEqual("PASS", ran.stdout.strip(), ran.stdout + ran.stderr)


if __name__ == "__main__":
    unittest.main()
