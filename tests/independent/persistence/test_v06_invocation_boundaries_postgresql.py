"""Leave real PostgreSQL in charge of limit decisions, revocation and uncertain effects."""
import json
import unittest
import uuid

from test_t05_postgresql import DisposablePostgreSqlFixture, ROOT


class InvocationBoundaries(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/invocation-boundaries"

    @classmethod
    def prepare_databases(cls):
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        project = ROOT / "tests/independent/governance/InvocationBoundaries/InvocationBoundaries.csproj"
        cls.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1")
        cls.program = project.parent / "bin/Debug/net10.0/InvocationBoundaries.dll"

    def test_limits_revocation_and_uncertainty(self):
        jobs = [str(uuid.uuid4()) for _ in range(6)]
        member = self.command("dotnet", str(self.program), str(self.port), *jobs, data=self.password + "\n").stdout.strip()
        uuid.UUID(member)
        rows = self.sql("orchestrix_test", (ROOT / "scripts/postgresql/export-governance.sql").read_text()).stdout
        rows = [json.loads(line) for line in rows.splitlines() if line.startswith("{")]
        scoped = [[(r, r["governance"]) for r in rows if r.get("job") == job and r.get("governance")] for job in jobs]
        print("Evidence types by fixture case", [[(r["kind"], g["rule"], g["outcome"],
                                                   g.get("resource"), g.get("adapter"), g.get("after"))
                                                  for r, g in events] for events in scoped], flush=True)
        for events, rule, resource in ((scoped[0], 14, 5), (scoped[1], 13, 11)):
            matching = [(r, g) for r, g in events if g["rule"] == rule and g.get("resource") == resource]
            if len(matching) != 1:
                print("Limit evidence types:", [(r["kind"], g["rule"], g.get("resource"), g.get("after"))
                                                for r, g in events], flush=True)
            self.assertEqual(1, len(matching))
            (row, limit), = matching
            self.assertEqual((member, 2, 4, None), (limit["actor"], limit["outcome"], limit["after"], row["dispatch"]))
        for events, adapter in ((scoped[2], 4), (scoped[3], 3)):
            matching = [(r, g) for r, g in events if r["kind"] == "settlement" and g.get("adapter") == adapter]
            if len(matching) != 1:
                print("Adapter evidence types:", adapter, [(r["kind"], g["rule"], g.get("adapter"), g.get("after"))
                                                         for r, g in events], flush=True)
            self.assertEqual(1, len(matching))
            (row, refused), = matching
            self.assertEqual((member, 4, row["dispatch"]), (refused["actor"], refused["outcome"], refused["request"]))
        gates = [(r, g) for r, g in scoped[4] if r["kind"] == "dispatch-input"
                 and g["rule"] == 14 and g["outcome"] == 2]
        if len(gates) != 1:
            print("Revocation evidence types:", [(r["kind"], g["rule"], g["outcome"], g.get("after"))
                                                  for r, g in scoped[4]], flush=True)
        self.assertEqual(1, len(gates))
        (gate, withdrawal), = gates
        (effect, unknown) = [(r, g) for r, g in scoped[4] if r["kind"] == "settlement" and g["outcome"] == 4]
        self.assertEqual((member, gate["dispatch"], gate["dispatch"], 12),
                         (withdrawal["actor"], withdrawal["request"], effect["dispatch"], withdrawal["after"]))
        self.assertEqual((member, gate["dispatch"]), (unknown["actor"], unknown["request"]))
        self.assertEqual(0, effect["state"])
        (pending, retained) = [(r, g) for r, g in scoped[5] if r["kind"] == "security-decision" and g["outcome"] == 4]
        self.assertEqual((member, pending["dispatch"], 3, 4),
                         (retained["actor"], retained["request"], retained["before"], retained["after"]))
        resolutions = [(r, g) for r, g in scoped[5] if r["kind"] == "settlement" and g["outcome"] == 5]
        if len(resolutions) != 1:
            print("Terminal evidence types:", [(r["kind"], g["rule"], g["outcome"], g.get("after"))
                                                for r, g in scoped[5]], flush=True)
        self.assertEqual(1, len(resolutions))
        (resolved, attribution), = resolutions
        self.assertEqual((13, 4, 5), (attribution["rule"], attribution["before"], attribution["after"]))
        self.assertNotEqual(member, attribution["actor"])
        self.assertEqual(1, sum(1 for row in rows if (decision := row.get("governance")) and
                                decision["request"] == attribution["request"] and decision["outcome"] == 1))
