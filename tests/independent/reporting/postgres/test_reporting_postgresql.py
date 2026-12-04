"""T08 real both-lineage store checks plus existing T05 acceptance after additive migrations."""
import importlib.util
from pathlib import Path
import shutil
import unittest
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[4]
SPEC = importlib.util.spec_from_file_location("reporting_pg_base", ROOT / "tests/independent/persistence/test_t05_postgresql.py")
HELPERS = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(HELPERS)


class ReportingPostgreSqlAcceptance(HELPERS.T05PostgreSqlAcceptance):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        try:
            folder=cls.root / "reporting"
            folder.mkdir()
            project=folder / "Reporting.csproj"
            project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup><ItemGroup><ProjectReference Include="{escape(str(ROOT / 'src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj'))}"/></ItemGroup></Project>''')
            (folder / "Program.cs").write_text(Path(__file__).with_name("ReportingPostgresChecks.cs").read_text())
            cls.command("dotnet","build",str(project),"--disable-build-servers","-m:1")
            cls.reporting_dll=folder / "bin/Debug/net10.0/Reporting.dll"
        except Exception:
            cls.tearDownClass()
            raise

    @classmethod
    def tearDownClass(cls):
        if getattr(cls, "started", False):
            cls.command("pg_ctl", "-D", str(cls.data), "-m", "fast", "-w", "stop")
            cls.started = False
        # Keep this suite's evidence in its own directory; do not overwrite T05 logs.
        diagnostics=ROOT / "diagnostics/t08-postgresql"
        diagnostics.mkdir(parents=True,exist_ok=True)
        if (cls.root / "verification.log").exists():
            shutil.copyfile(cls.root / "verification.log",diagnostics / "verification.log")
        cls.tmp.cleanup()

    def test_05_reporting_durability_grants_and_revocation(self):
        for lineage in ("legacy","portable"):
            result=self.command("dotnet",str(self.reporting_dll),lineage,"write",str(self.port),data=self.password+"\n")
            print(result.stdout.strip())
            self.assertIn("13 passed, 0 failed, 0 skipped",result.stdout)
        self.command("pg_ctl","-D",str(self.data),"-m","fast","-w","stop")
        type(self).started=False
        type(self).start()
        for lineage in ("legacy","portable"):
            result=self.command("dotnet",str(self.reporting_dll),lineage,"restart",str(self.port),data=self.password+"\n")
            print(result.stdout.strip())
            self.assertIn("10 passed, 0 failed, 0 skipped",result.stdout)
        for db,runtime in (("engineering_orchestrator_test","orchestrator_test"),("t05_portable_test","t05_portable_runtime")):
            answer=self.sql(db,"SELECT has_table_privilege(current_user,'observability.reporting_events','SELECT') AND has_table_privilege(current_user,'observability.reporting_events','INSERT') AND has_table_privilege(current_user,'observability.reporting_events','DELETE') AND NOT has_table_privilege(current_user,'observability.reporting_events','UPDATE,TRUNCATE,REFERENCES,TRIGGER');",runtime)
            self.assertEqual(answer.stdout.strip(),"t")
            rejected=self.sql(db,"UPDATE observability.reporting_events SET payload=payload;",runtime,expected=None)
            self.assertNotEqual(rejected.returncode,0)
            self.assertIn("permission denied",rejected.stdout)

    def test_06_portable_reporting_privilege_drift_rejected(self):
        for mutation,restore in (
            ("REVOKE DELETE ON observability.reporting_events FROM t05_portable_runtime;", "GRANT DELETE ON observability.reporting_events TO t05_portable_runtime;"),
            ("GRANT UPDATE ON observability.reporting_events TO t05_portable_runtime;", "REVOKE UPDATE ON observability.reporting_events FROM t05_portable_runtime;")):
            self.sql("t05_portable_test","SET ROLE t05_portable_owner; " + mutation)
            try:
                result=self.command("dotnet",str(self.reporting_dll),"portable","reject-boundary",str(self.port),data=self.password+"\n")
                print(result.stdout.strip())
                self.assertIn("2 passed, 0 failed, 0 skipped",result.stdout)
            finally:
                self.sql("t05_portable_test","SET ROLE t05_portable_owner; " + restore)
        self.probe("portable","read")

if __name__=="__main__":
    unittest.main(verbosity=2)
