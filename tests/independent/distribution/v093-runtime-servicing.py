import importlib.util
from pathlib import Path
import unittest


source = Path(__file__).resolve().parents[3] / "scripts/distribution/build.py"
spec = importlib.util.spec_from_file_location("distribution_build", source)
build = importlib.util.module_from_spec(spec)
spec.loader.exec_module(build)
RID = "linux-arm64"
CORE = f"Microsoft.NETCore.App.Runtime.{RID}"
WEB = f"Microsoft.AspNetCore.App.Runtime.{RID}"


def packs(*entries):
    return [(entry, "runtimepack") for entry in entries]


class RuntimeServicingChecks(unittest.TestCase):
    def test_vendor_fixed_sdk_bands(self):
        for sdk in ("10.0.116", "10.0.405", "10.0.406"):
            build.require_serviced_sdk(sdk)

    def test_unserviced_or_unqualified_sdk_denied(self):
        for sdk in ("10.0.115", "10.0.404", "10.0.405-preview.1", "11.0.101"):
            with self.assertRaisesRegex(ValueError, "serviced .NET 10 SDK"):
                build.require_serviced_sdk(sdk)

    def test_worker_requires_both_serviced_runtime_packs(self):
        build.require_serviced_runtime(packs(CORE + "/10.0.16", WEB + "/10.0.16"), "Confluxor.Worker", RID)
        for old in (CORE, WEB):
            with self.assertRaisesRegex(ValueError, "stable .NET 10.0 runtime pack"):
                build.require_serviced_runtime(packs(CORE + ("/10.0.15" if old == CORE else "/10.0.16"),
                                                     WEB + ("/10.0.15" if old == WEB else "/10.0.16")),
                                               "Confluxor.Worker", RID)

    def test_absence_duplicate_or_foreign_pack_are_denied(self):
        for observed in (packs(CORE + "/10.0.16"), packs(CORE + "/10.0.16", WEB + "/10.0.16", WEB + "/10.0.17"),
                         packs(CORE + "/10.0.16", "Microsoft.AspNetCore.App.Runtime.osx-arm64/10.0.16")):
            with self.assertRaisesRegex(ValueError, "must publish one exact"):
                build.require_serviced_runtime(observed, "Confluxor.Worker", RID)

    def test_cli_does_not_require_web_framework(self):
        build.require_serviced_runtime(packs(CORE + "/10.0.16"), "confluxor", RID)
        with self.assertRaises(ValueError):
            build.require_serviced_runtime([], "confluxor", RID)

    def test_restored_apphost_requires_serviced_stable_identity(self):
        build.require_serviced_pack("10.0.16", "Microsoft.NETCore.App.Host.linux-arm64")
        for version in ("10.0.15", "10.0.16-rc.1", "11.0.0", "10.0.016"):
            with self.assertRaises(ValueError):
                build.require_serviced_pack(version, "Microsoft.NETCore.App.Host.linux-arm64")


if __name__ == "__main__":
    unittest.main(verbosity=2)
