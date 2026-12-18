"""Check the production Worker handoff predicate in a disposable PostgreSQL cluster."""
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
source = (repo / "src/Confluxor.Persistence.PostgreSql/PostgreSqlDispatchAuthority.cs").read_text()
sql = source.split("OriginalAuthorStillUnresolvedAsync", 1)[1].split('"""', 2)[1]
fixture = Path(__file__).with_name("worker-handoff.sql").read_text()
assert fixture.count("/* production predicate */") == 1
cluster = root / "cluster"

def run(tool, *arguments, data=None):
    subprocess.run([str(args.postgres_bin / tool), *map(str, arguments)],
                   input=data, check=True, text=True)

run("initdb", "-D", cluster, "-U", "fixture", "-A", "trust", "--locale=C")
with tempfile.TemporaryDirectory(prefix="cxhand-", dir="/private/tmp") as sock:
    try:
        run("pg_ctl", "-D", cluster, "-l", root / "server.log", "-w", "start",
            "-o", f"-c listen_addresses='' -c unix_socket_directories={sock}")
        run("psql", "-X", "-h", sock, "-U", "fixture", "-d", "postgres", "-v", "ON_ERROR_STOP=1",
            data=fixture.replace("/* production predicate */", sql))
    finally:
        if (cluster / "postmaster.pid").exists():
            run("pg_ctl", "-D", cluster, "-m", "fast", "-w", "stop")
