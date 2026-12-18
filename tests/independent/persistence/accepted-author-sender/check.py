"""Exercise the migration's recovery predicate with synthetic PostgreSQL rows."""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("postgres_bin", type=Path)
    parser.add_argument("evidence", type=Path)
    args = parser.parse_args()
    repo = Path(__file__).resolve().parents[4]
    migration = repo / ("src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/"
                        "portable.1046__subscription_sender_author_recovery.sql")
    sql = migration.read_text()
    start = sql.index("        recovery := parent_checkpoint")
    end = sql.index("    END IF;\n\n    -- Read only the requested source", start)
    predicate = sql[start:end]
    fixture = Path(__file__).with_name("fixture.sql").read_text()
    assert fixture.count("/* recovery predicate */") == 1
    script = fixture.replace("/* recovery predicate */", predicate)
    root = args.evidence.resolve(strict=True)
    assert root.is_dir() and root.stat().st_mode & 0o077 == 0
    cluster = root / "cluster"
    env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}

    def run(tool, *argv, data=None):
        return subprocess.run([str(args.postgres_bin / tool), *map(str, argv)], input=data,
                              env=env, check=True, text=True)

    run("initdb", "-D", cluster, "-U", "fixture", "-A", "trust", "--locale=C")
    with tempfile.TemporaryDirectory(prefix="cxsql-", dir="/private/tmp") as socket:
        try:
            run("pg_ctl", "-D", cluster, "-l", root / "postgres.log", "-w", "start",
                "-o", f"-c listen_addresses='' -c unix_socket_directories={socket}")
            run("psql", "-X", "-h", socket, "-U", "fixture", "-d", "postgres", "-v", "ON_ERROR_STOP=1", data=script)
            run("pg_ctl", "-D", cluster, "-m", "fast", "-w", "restart",
                "-o", f"-c listen_addresses='' -c unix_socket_directories={socket}")
            run("psql", "-X", "-h", socket, "-U", "fixture", "-d", "postgres", "-v", "ON_ERROR_STOP=1",
                data="SELECT fixture.verify(true, 'cold restart preserves previous holds');")
        finally:
            if (cluster / "postmaster.pid").exists():
                run("pg_ctl", "-D", cluster, "-m", "fast", "-w", "stop")


if __name__ == "__main__":
    main()
