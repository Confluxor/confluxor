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

    def test_guide_holds_no_developer_paths(self):
        self.assertNotIn("/Users/", self.guide())


if __name__ == "__main__":
    unittest.main()
