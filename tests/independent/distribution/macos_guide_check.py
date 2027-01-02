"""Check the macOS installation guide against the files it describes; no host state is touched."""

from pathlib import Path
import re
import unittest


ROOT = Path(__file__).resolve().parents[3]
GUIDE = ROOT / "docs/deployment/macos-setup.md"


def read(relative):
    return (ROOT / relative).read_text(encoding="utf-8")


class MacGuideTests(unittest.TestCase):
    def guide(self):
        self.assertTrue(GUIDE.is_file(), "the macOS guide is missing")
        return GUIDE.read_text(encoding="utf-8")

    def test_links_resolve(self):
        targets = re.findall(r"\]\((?!https?:)([^)#]+)", self.guide())
        self.assertTrue(targets)
        for target in targets:
            self.assertTrue((GUIDE.parent / target).exists(), target)

    def test_the_installation_page_links_the_guide(self):
        self.assertIn("deployment/macos-setup.md", read("docs/installation.md"))

    def test_menu_choices_match_local_setup(self):
        menu = dict(re.findall(r"printf '(\d)\. ([^\\]+)\\n'", read("deploy/distribution/runtime/local-setup.command")))
        named = re.findall(r"choose \*\*(\d)\. ([^*]+)\*\*", self.guide())
        self.assertTrue(named)
        for number, label in named:
            self.assertEqual(menu.get(number), label, number)

    def test_local_commands_exist(self):
        host = read("tools/ConfluxorHost/MacLocalInstallation.cs")
        verbs = re.findall(r"ConfluxorHost local(?: --profile \S+)? ([a-z-]+)", self.guide())
        self.assertTrue(verbs)
        for verb in verbs:
            self.assertIn(f'"{verb}"', host, verb)

    def test_installed_paths_and_identifiers_match_packaging(self):
        guide, installers = self.guide(), read("scripts/distribution/installers.py")
        for path in ("Applications/Confluxor", "usr/local/lib/confluxor/cli"):
            self.assertIn(path, installers)
            self.assertIn("/" + path, guide)
        self.assertIn('paths / "confluxor-cli"', installers)
        self.assertIn("/private/etc/paths.d/confluxor-cli", guide)
        self.assertIn('APPLE_PACKAGE_PREFIX = "io.github.mmeshref.confluxor"', installers)
        for product in ("runtime", "cli"):
            self.assertIn(f"io.github.mmeshref.confluxor.{product}", guide)
        self.assertIn("sudo rmdir /usr/local/lib/confluxor\n", guide)

    def test_build_steps_match_the_build_tools(self):
        guide = self.guide()
        tools = read("scripts/distribution/build.py") + read("scripts/distribution/installers.py")
        for script in ("build.py", "installers.py build"):
            self.assertIn("scripts/distribution/" + script, guide)
        section = guide.split("## Build the packages")[1].split("\n## ")[0]
        flags = re.findall(r"(--[a-z][a-z-]+)", "".join(re.findall(r"```bash\n(.*?)```", section, re.S)))
        for flag in {"--version", "--output", "--rid", "--with-portal", "--format", "--product", "--payload"}:
            self.assertIn(flag, flags)
        for flag in set(flags):
            self.assertIn(f'"{flag}"', tools, flag)
        self.assertIn("CONFLUXOR_ENGINEERING_CUSTODY", guide)
        sdk = re.search(r'"version": "(\d+)', read("global.json")).group(1)
        self.assertIn(f".NET SDK {sdk}", guide)
        bounds = re.search(r"(\d+) <= patch < (\d+) or (\d+) <= patch < (\d+)", tools).groups()
        for first, end in (bounds[:2], bounds[2:]):
            self.assertIn(f"10.0.{first} to 10.0.{int(end) - 1}", guide)
        self.assertIn("Command Line Tools", guide)
        outputs = re.findall(r'installers\.py build .*?--output "([^"]+)"', section.replace("\\\n", " "))
        self.assertEqual(len(outputs), 2)
        self.assertEqual(len(set(outputs)), 1, "seal reads both packages from one folder")
        self.assertIn(f'installers.py seal --packages "{outputs[0]}"', section.replace("\\\n", " "))
        for name in ("NATIVE-SHA256SUMS", "native-packages.json"):
            self.assertIn(f'"{name}"', tools)
            self.assertIn(name, guide)
        self.assertIn("shasum -a 256 -c NATIVE-SHA256SUMS", guide)

    def test_guide_holds_no_developer_paths(self):
        self.assertNotIn("/Users/", self.guide())


if __name__ == "__main__":
    unittest.main()
