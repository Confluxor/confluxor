"""Run the scoped sender's actual recovery predicate against old and refreshed qualifications."""

import argparse
from pathlib import Path
import subprocess
import tempfile

parser = argparse.ArgumentParser()
parser.add_argument("postgres_bin", type=Path)
parser.add_argument("evidence", type=Path)
args = parser.parse_args()
root = args.evidence.resolve(strict=True)
assert root.is_dir() and root.stat().st_mode & 0o077 == 0

repo = Path(__file__).resolve().parents[4]
migration = (repo / "src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/"
             "portable.1047__subscription_sender_recovery_continuity.sql").read_text()
start = migration.index("        recovery := parent_checkpoint")
end = migration.index("    END IF;\n\n    -- Read only the requested source", start)
predicate = migration[start:end]
fixture = Path(__file__).with_name("fixture.sql").read_text()
setup, _ = fixture.split("SELECT fixture.verify(true,", 1)
setup = setup.replace("job_version int, payload jsonb);", "job_version int, payload jsonb, event_id uuid);")
setup = setup.replace("'Qualification','qualification')));", "'Qualification',repeat('a',64))),NULL);")
setup = setup.replace("    recovery jsonb;", """    recovery jsonb;
    previous_qualification text;
    parent_row record;""")
setup = setup.replace("    SELECT fixture.id(3)", """    SELECT 2 AS job_version INTO parent_row;
    SELECT fixture.id(3)""")
setup = setup.replace("p_qualification text := 'qualification';", "p_qualification text := repeat('b',64);")
setup = setup.replace("'PermitSha256',repeat('a',64)", "'PermitSha256',repeat('c',64),'PreviousQualification',current_setting('fixture.previous')")
assert setup.count("/* recovery predicate */") == 1
setup = setup.replace("/* recovery predicate */", predicate)
cases = """
SELECT set_config('fixture.previous',repeat('a',64),false);
SELECT fixture.verify(false,'missing original parent checkpoint denied');
INSERT INTO orchestration.clarification_events VALUES
  (fixture.id(4),1,'{"Inputs":{"EngineeringIntent":{"RouteVersion":"REPLACE"}}}',fixture.id(5));
SELECT fixture.verify(true,'same grant replacement uses separate old and current qualifications');
SELECT fixture.verify(false,'substituted original dispatch denied',true,fixture.id(9));
SELECT set_config('fixture.previous',repeat('b',64),false);
SELECT fixture.verify(false,'current epoch cannot stand for original epoch');
SELECT set_config('fixture.previous',repeat('d',64),false);
SELECT fixture.verify(false,'unknown predecessor epoch denied');
SELECT set_config('fixture.previous',repeat('a',64),false);
BEGIN;
UPDATE orchestration.clarification_events SET payload=payload||'{"RetainsEngineeringOutput":true}' WHERE job_id=fixture.id(1);
SELECT fixture.verify(false,'newly retained output denies dispatch');
ROLLBACK;
BEGIN;
UPDATE accounting.resource_reservations SET held_amount=0 WHERE account_id=2;
SELECT fixture.verify(false,'missing original reservation denies dispatch');
ROLLBACK;
SELECT fixture.verify(false,'managed replacement denied',false);
""".replace("REPLACE","a"*64)
cluster = root / "cluster"

def run(tool, *arguments, data=None):
    subprocess.run([str(args.postgres_bin / tool), *map(str, arguments)],
                   input=data, check=True, text=True)

run("initdb", "-D", cluster, "-U", "fixture", "-A", "trust", "--locale=C")
with tempfile.TemporaryDirectory(prefix="cxqual-", dir="/private/tmp") as socket:
    options = f"-c listen_addresses='' -c unix_socket_directories={socket}"
    try:
        run("pg_ctl", "-D", cluster, "-l", root / "server.log", "-w", "start", "-o", options)
        psql = ("-X", "-h", socket, "-U", "fixture", "-d", "postgres", "-v", "ON_ERROR_STOP=1")
        run("psql", *psql, data=setup + cases)
        run("pg_ctl", "-D", cluster, "-m", "fast", "-w", "restart", "-o", options)
        run("psql", *psql, data="SELECT set_config('fixture.previous',repeat('a',64),false);"
            "SELECT fixture.verify(true,'restart preserves exact predecessor and reservations');")
    finally:
        if (cluster / "postmaster.pid").exists():
            run("pg_ctl", "-D", cluster, "-m", "fast", "-w", "stop")
