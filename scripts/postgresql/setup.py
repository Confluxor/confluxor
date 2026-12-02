#!/usr/bin/env python3
"""Operator entry points for the dedicated PostgreSQL 17 cluster."""
import argparse
import base64
import ctypes as c
import fcntl
import hashlib
import hmac
import json
import os
from pathlib import Path
import platform
import re
import resource
import secrets
import shutil
import stat
import subprocess
import sys
import tempfile
import time
from contextlib import contextmanager

SOURCE = Path(__file__).resolve()
DATABASES = (
    ("engineering_orchestrator", "orchestrator_owner", "orchestrator_migrator", "orchestrator_app"),
    ("engineering_orchestrator_test", "orchestrator_test_owner", "orchestrator_test_migrator", "orchestrator_test"),
)
ACCOUNTS = {
    "orchestrator_app": "app", "orchestrator_migrator": "migrator",
    "orchestrator_test": "test", "orchestrator_test_migrator": "test-migrator",
}
ROLES = {
    "orchestrator_owner": (False, -1), "orchestrator_migrator": (True, 3),
    "orchestrator_app": (True, 20), "orchestrator_test_owner": (False, -1),
    "orchestrator_test_migrator": (True, 3), "orchestrator_test": (True, 10),
}
HOSTS = ("/tmp", "127.0.0.1", "::1")
ADMIN_NAME = re.compile(r"[a-zA-Z_0-9][a-zA-Z_0-9.-]{0,62}\Z")
HEX_PASSWORD = re.compile(rb"[0-9a-fA-F]{64}\Z")
LOCK_SQL = "SELECT pg_catalog.pg_advisory_xact_lock(8170828);\n"
# An administrative psql session needs no password or user-specific startup files.
PG_ENV = {
    "LC_ALL": "C", "PGSSLMODE": "disable",
    "PGGSSENCMODE": "disable", "PGCONNECT_TIMEOUT": "3",
    "PGOPTIONS": "-c search_path=pg_catalog -c statement_timeout=5000 -c lock_timeout=3000"
                 " -c client_min_messages=warning",
}
EXEC_ENV = {"PATH": "/usr/bin:/bin:/usr/sbin:/sbin", "LC_ALL": "C"}


class Stop(Exception):
    """An operator-facing error containing only fixed or allowlisted text."""


class SubprocessTimeout(Stop):
    pass


class SubprocessExecutionFailure(Stop):
    pass


class NativeCredentialFailure(Stop):
    """A fixed native Keychain retrieval classification."""


def require(condition, message):
    if not condition:
        raise Stop(message)


def run(args, payload=None, env=None, timeout=12, keep_timeout_output=False):
    try:
        return subprocess.run(
            args, input=payload, stdin=subprocess.DEVNULL if payload is None else None,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout,
            env=env if env is not None else EXEC_ENV, check=False,
        )
    except subprocess.TimeoutExpired as error:
        if keep_timeout_output:
            return subprocess.CompletedProcess(args, 124, error.stdout or b"", b"")
        raise SubprocessTimeout("A required subprocess exceeded its deadline.") from None
    except OSError:
        raise SubprocessExecutionFailure("A required subprocess could not run or exceeded its deadline.") from None


def discover(*names):
    def candidate(directory, name):
        path = Path(directory) / name
        if not path.is_file() or not os.access(path, os.X_OK):
            return None
        result = run([str(path), "--version"])
        prefix = "PostgreSQL" if name == "pg_config" else f"{name} (PostgreSQL)"
        if result.returncode == 0 and re.match(re.escape(prefix.encode()) + rb" 17\.\d+\b", result.stdout):
            return path.resolve()
        return None

    directories = list(dict.fromkeys(Path(p).resolve() for p in os.get_exec_path() if p))
    for directory in directories:
        tools = {name: candidate(directory, name) for name in names}
        if all(tools.values()):
            return tools
    brew = shutil.which("brew")
    if brew:
        result = run([brew, "--prefix", "postgresql@17"],
                     env={**EXEC_ENV, "HOMEBREW_NO_AUTO_UPDATE": "1"}, timeout=5)
        if result.returncode == 0:
            directory = Path(os.fsdecode(result.stdout.strip())) / "bin"
            if directory.is_absolute():
                tools = {name: candidate(directory, name) for name in names}
                if all(tools.values()):
                    return tools
    raise Stop("A matching PostgreSQL 17 tool directory is required on PATH or in Homebrew.")


def literal(value):
    return "'" + value.replace("'", "''") + "'"


def sql_list(items):
    return ", ".join(map(literal, items))


@contextmanager
def postgres_environment():
    with tempfile.TemporaryDirectory(prefix="orchestrator-pgpass-") as directory:
        password_file = Path(directory).resolve() / "pgpass"
        write_new(password_file, b"", 0o600)
        yield {**PG_ENV, "PGPASSFILE": str(password_file)}


class Cluster:
    def __init__(self, pg_env):
        self.pg_env = pg_env
        # Resolve the real OS identity, independently of LOGNAME/USER environment values.
        import pwd
        self.admin = pwd.getpwuid(os.getuid()).pw_name
        require(ADMIN_NAME.fullmatch(self.admin) and self.admin not in ROLES,
                "The OS administrator name is unsupported or conflicts with a managed role.")
        self.tools = discover("psql", "pg_ctl", "pg_config")
        metadata = self.json("""
            SELECT json_build_object(
              'version', current_setting('server_version_num')::int,
              'admin', session_user = current_user AND
                       (SELECT rolsuper FROM pg_roles WHERE rolname = session_user),
              'port', current_setting('port'), 'socket', current_setting('unix_socket_directories'),
              'listen', current_setting('listen_addresses'), 'tls', current_setting('ssl'),
              'encryption', current_setting('password_encryption'),
              'messages', current_setting('lc_messages'),
              'hba', current_setting('hba_file'), 'data', current_setting('data_directory'));
        """)
        require(metadata["admin"] and 170000 <= metadata["version"] < 180000,
                "A PostgreSQL 17 superuser matching the OS identity is required over the Unix socket.")
        listen = {part.strip() for part in metadata["listen"].split(",")}
        require(listen == {"localhost"} or listen == {"127.0.0.1", "::1"},
                "Expected IPv4 and IPv6 loopback-only PostgreSQL listeners.")
        require(metadata["port"] == "5432" and metadata["socket"] == "/tmp"
                and metadata["tls"] == "off" and metadata["encryption"] == "scram-sha-256",
                "Expected port 5432, only the /tmp socket, TLS off and SCRAM password encryption.")
        require(re.fullmatch(r"(C|POSIX|en_US)([.@][a-zA-Z0-9_-]+)?", metadata["messages"]),
                "English PostgreSQL messages are required to classify authentication failures.")
        self.hba = Path(metadata["hba"])
        self.data = Path(metadata["data"])
        require(self.hba.is_absolute() and self.data.is_absolute(),
                "PostgreSQL reported unsupported configuration paths.")
        self._library = None

    def sql(self, sql, db="postgres", error="An administrative PostgreSQL command failed."):
        result = run([self.tools["psql"], "-X", "-w", "-qAt", "-v", "ON_ERROR_STOP=1",
                      "-h", "/tmp", "-p", "5432", "-U", self.admin, "-d", db],
                     ("SET standard_conforming_strings = on;\n" + sql + "\n").encode(),
                     self.pg_env, timeout=20)
        require(result.returncode == 0 and not result.stderr, error)
        return result.stdout.decode().strip()

    def json(self, sql, db="postgres"):
        return json.loads(self.sql(sql, db))

    def probe(self, host, db, role, password=None, operation="connect", auth="any"):
        if self._library is None:
            result = run([self.tools["pg_config"], "--libdir"])
            require(result.returncode == 0, "Could not discover the PostgreSQL 17 libpq directory.")
            libdir = Path(os.fsdecode(result.stdout.strip()))
            library = libdir / "libpq.dylib"
            require(libdir.is_absolute() and library.is_file(), "PostgreSQL 17 libpq.dylib is required.")
            self._library = library
        result = run([sys.executable, "-I", SOURCE, "_probe", self._library, host,
                      db, role, operation, auth], password or b"", self.pg_env, timeout=10)
        if result.returncode != 0 or result.stderr:
            return "other"
        outcome = result.stdout.decode("ascii").strip()
        return outcome if outcome in {"ok", "password", "missing", "hba", "denied", "other"} else "other"

    def active_hardening(self):
        if (self.probe("/tmp", "postgres", self.admin, auth="none") != "ok"
                or any(self.probe(host, "postgres", self.admin) != "hba" for host in HOSTS[1:])):
            return False
        # PostgreSQL issues a mock SCRAM challenge even when a matching role
        # has no password or does not yet exist.
        return all(self.probe(host, db, role, auth="scram-sha-256") == "missing"
                   for db, _, migrator, runtime in DATABASES for role in (migrator, runtime)
                   for host in HOSTS)

    def parsed_hba(self, expected_count):
        actual_count = self.json("""
            SELECT CASE WHEN count(*) FILTER (WHERE error IS NOT NULL) = 0
                        THEN count(*) ELSE -1 END FROM pg_hba_file_rules;
        """)
        require(actual_count == expected_count,
                "PostgreSQL rejected the authentication file or reported an unexpected rule count.")


def classify_connection_error(message):
    # libpq provides no PGresult/SQLSTATE for failed connection establishment.
    # Require one whole English failure line. A refused/timed-out connection or an
    # ambiguous multi-error result never satisfies an expected authentication denial.
    match = re.fullmatch(rb"connection to server [^\n]+ failed: ([^\n]+)\n?", message)
    if not match:
        return "other"
    reason = match[1]
    if re.fullmatch(rb'FATAL:\s+password authentication failed for user "[^"\n]+"', reason):
        return "password"
    if reason == b"fe_sendauth: no password supplied":
        return "missing"
    if re.fullmatch(rb'FATAL:\s+pg_hba\.conf rejects connection for host '
                    rb'"[^"\n]+", user "[^"\n]+", database "[^"\n]+", no encryption', reason):
        return "hba"
    return "other"


def libpq_probe(library, host, db, role, operation, auth):
    password = sys.stdin.buffer.read(65)
    require(not password or HEX_PASSWORD.fullmatch(password), "Invalid probe input.")
    lib = c.CDLL(library)
    signatures = (
        ("PQconnectdbParams", c.c_void_p, c.POINTER(c.c_char_p), c.POINTER(c.c_char_p), c.c_int),
        ("PQstatus", c.c_int, c.c_void_p),
        ("PQerrorMessage", c.c_char_p, c.c_void_p),
        ("PQfinish", None, c.c_void_p),
        ("PQexec", c.c_void_p, c.c_void_p, c.c_char_p),
        ("PQresultStatus", c.c_int, c.c_void_p),
        ("PQresultErrorField", c.c_char_p, c.c_void_p, c.c_int),
        ("PQclear", None, c.c_void_p),
        ("PQsetNoticeReceiver", c.c_void_p, c.c_void_p,
         c.CFUNCTYPE(None, c.c_void_p, c.c_void_p), c.c_void_p),
    )
    for name, returns, *arguments in signatures:
        function = getattr(lib, name)
        function.restype, function.argtypes = returns, arguments

    options = {
        b"host": host.encode(), b"port": b"5432", b"dbname": db.encode(), b"user": role.encode(),
        b"password": password, b"application_name": b"orchestrator-security-probe",
    }
    if auth != "any":
        options[b"require_auth"] = auth.encode()
    values = c.c_char_p * (len(options) + 1)
    conn = lib.PQconnectdbParams(values(*options, None), values(*options.values(), None), 0)
    require(conn, "Could not allocate a PostgreSQL connection.")
    try:
        if lib.PQstatus(conn) != 0:  # CONNECTION_OK
            return classify_connection_error(lib.PQerrorMessage(conn))
        if operation == "connect":
            return "ok"
        # Drop notices and emit only a fixed result tag.
        receiver = lib.PQsetNoticeReceiver.argtypes[1](lambda arg, result: None)
        lib.PQsetNoticeReceiver(conn, receiver, None)
        result = lib.PQexec(conn, operation.encode())
        require(result, "Could not allocate a PostgreSQL result.")
        try:
            if lib.PQresultStatus(result) == 1:  # PGRES_COMMAND_OK
                return "ok"
            return "denied" if lib.PQresultErrorField(result, ord("C")) == b"42501" else "other"
        finally:
            lib.PQclear(result)
    finally:
        lib.PQfinish(conn)


def rules(admin):
    allow = [f'local all "{admin}" peer']
    for db, _, migrator, runtime in DATABASES:
        pair = f"{migrator},{runtime}"
        allow.extend(f"{transport} {db} {pair}{address} scram-sha-256" for transport, address in (
            ("local", ""), ("host", " 127.0.0.1/32"), ("host", " ::1/128")))
    return (allow + ["local replication all reject", "host replication all 0.0.0.0/0 reject",
                     "host replication all ::/0 reject", "local all all reject",
                     "host all all 0.0.0.0/0 reject", "host all all ::/0 reject"])


LEGACY_RULES = {
    "local all all trust", "host all all 127.0.0.1/32 trust", "host all all ::1/128 trust",
    "local replication all trust", "host replication all 127.0.0.1/32 trust",
    "host replication all ::1/128 trust",
}


def hba_state(content, admin):
    if b"\\" in content or b"\x00" in content:
        return "unknown"
    records = (line.partition("#")[0].strip() for line in content.decode("ascii").splitlines())
    lines = [re.sub(r"[ \t]+", " ", line) for line in records if line]
    if len(lines) == 6 and set(lines) == LEGACY_RULES:
        return "legacy"
    if len(lines) != 13:
        return "unknown"
    normalized = []
    for line in lines:
        fields = line.split()
        if fields and fields[-1] == "scram-sha-256" and len(fields) in (4, 5):
            fields[2] = ",".join(sorted(fields[2].split(","), reverse=True))
        if line == f"local all {admin} peer" and admin not in {"all", "replication", "sameuser", "samerole"}:
            fields[2] = f'"{admin}"'
        normalized.append(" ".join(fields))
    expected = rules(admin)
    # Allow order differences within disjoint groups. The final catch-alls must
    # follow every allow and every explicit physical replication reject.
    if (set(normalized[:7]) == set(expected[:7]) and set(normalized[7:10]) == set(expected[7:10])
            and set(normalized[10:]) == set(expected[10:])):
        return "hardened"
    return "unknown"


def checked_path(path, directory=False, mode=None):
    info = path.lstat()
    kind = stat.S_ISDIR if directory else stat.S_ISREG
    require(kind(info.st_mode) and info.st_uid == os.getuid()
            and (directory or info.st_nlink == 1)
            and (mode is None or stat.S_IMODE(info.st_mode) == mode),
            "Unexpected file type, owner, link count or permissions. Review protected paths.")
    return info


def auth_snapshot(cluster):
    checked_path(cluster.data, directory=True)
    require(cluster.hba.parent.resolve() == cluster.hba.parent and
            cluster.hba.parent == cluster.data,
            "Only an authentication file directly under the data directory is supported.")
    info = checked_path(cluster.hba)
    require(stat.S_IMODE(info.st_mode) in {0o600, 0o640},
            "Expected a protected authentication file (0600 or 0640).")
    content = cluster.hba.read_bytes()
    state = hba_state(content, cluster.admin)
    require(state != "unknown", "Unknown authentication rules. Preserve the file and review manually.")
    cluster.parsed_hba(6 if state == "legacy" else 13)
    return state, content


def path_inside(path, parent):
    return path == parent or parent in path.parents


def work_dir(create=False):
    root = Path.home() / ".engineering-orchestrator"
    if SOURCE.name != "rollback.py":
        checkout = SOURCE.parents[2]
        require(not path_inside(root.resolve(), checkout), "Recovery and helper files must stay outside Git.")
    if create:
        root.mkdir(mode=0o700, exist_ok=True)
    checked_path(root, directory=True, mode=0o700)
    return root


@contextmanager
def operator_lock():
    try:
        root = work_dir(create=True)
        descriptor = os.open(root / "postgresql-security.lock",
                             os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600)
    except PermissionError:
        raise Stop("Permission denied opening the protected PostgreSQL operator lock.") from None
    try:
        info = os.fstat(descriptor)
        require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid()
                and info.st_nlink == 1 and stat.S_IMODE(info.st_mode) == 0o600,
                "The operator lock file is unsafe.")
        try:
            fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise Stop("Another PostgreSQL security operation holds the operator lock.") from None
        yield root
    finally:
        os.close(descriptor)


def write_new(path, content, mode):
    descriptor = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, mode)
    with os.fdopen(descriptor, "wb") as file:
        file.write(content)
        file.flush()
        os.fsync(file.fileno())


def sync_directory(path):
    descriptor = os.open(path, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


def replace_hba(path, before, after, mode=0o600):
    descriptor, temp = tempfile.mkstemp(prefix=".orchestrator-hba-", dir=path.parent)
    try:
        with os.fdopen(descriptor, "wb") as file:
            file.write(after)
            os.fchmod(file.fileno(), mode)
            file.flush()
            os.fsync(file.fileno())
        checked_path(path)
        require(path.read_bytes() == before, "Authentication file changed during the operation.")
        os.replace(temp, path)
        sync_directory(path.parent)
    finally:
        Path(temp).unlink(missing_ok=True)


def recovery_metadata(directory):
    checked_path(directory, directory=True, mode=0o700)
    for name, mode in (("pg_hba.conf.original", 0o600), ("metadata.json", 0o600), ("rollback.py", 0o700)):
        checked_path(directory / name, mode=mode)
    metadata = json.loads((directory / "metadata.json").read_text())
    backup = (directory / "pg_hba.conf.original").read_bytes()
    require(hashlib.sha256(backup).hexdigest() == metadata["sha256"]
            and metadata["mode"] in (0o600, 0o640)
            and hba_state(backup, metadata["admin"]) == "legacy",
            "The original authentication backup failed integrity validation.")
    return metadata, backup


def matching_recovery(directory, cluster):
    metadata, backup = recovery_metadata(directory)
    require((metadata["hba"], metadata["data"], metadata["admin"]) ==
            (str(cluster.hba), str(cluster.data), cluster.admin),
            "Existing recovery files refer to a different PostgreSQL cluster.")
    return metadata, backup


def prepare_recovery(cluster, root):
    state, content = auth_snapshot(cluster)
    directory = root / "postgresql-recovery"
    if os.path.lexists(directory):
        _, backup = matching_recovery(directory, cluster)
        require(state == "hardened" or backup == content, "Recovery backup differs from the current legacy file.")
        print("OK recovery files already exist and passed integrity checks.")
        return
    require(state == "legacy",
            "An already hardened file cannot recreate the original trust backup. Retain existing operator recovery materials.")
    metadata = {"hba": str(cluster.hba), "data": str(cluster.data), "admin": cluster.admin,
                "mode": stat.S_IMODE(checked_path(cluster.hba).st_mode),
                "sha256": hashlib.sha256(content).hexdigest()}
    staging = Path(tempfile.mkdtemp(prefix=".postgresql-recovery-", dir=root))
    try:
        write_new(staging / "pg_hba.conf.original", content, 0o600)
        write_new(staging / "metadata.json", json.dumps(metadata).encode(), 0o600)
        write_new(staging / "rollback.py", SOURCE.read_bytes(), 0o700)
        matching_recovery(staging, cluster)
        sync_directory(staging)
        require(not os.path.lexists(directory), "Recovery files appeared during preparation.")
        staging.rename(directory)
        sync_directory(root)
    finally:
        if staging.exists():
            shutil.rmtree(staging)
    print("OK original authentication backup and standalone rollback prepared and SHA-256 verified.")


def reload_using_ctl(pg_ctl, data):
    result = run([pg_ctl, "reload", "-D", data], timeout=8)
    require(result.returncode == 0, "PostgreSQL reload request failed. Consult the recovery instructions.")


def harden(cluster, root):
    state, content = auth_snapshot(cluster)
    if state == "hardened":
        require(cluster.active_hardening(), "The hardened rules on disk are not confirmed active.")
        print("OK expected hardened rules already present and active.")
        return
    directory = root / "postgresql-recovery"
    require(os.path.lexists(directory), "Prepare and verify the original authentication recovery backup first.")
    metadata, backup = matching_recovery(directory, cluster)
    require(backup == content, "Backup does not match the current legacy authentication configuration.")
    require(stat.S_IMODE(checked_path(cluster.hba).st_mode) == metadata["mode"],
            "Authentication file permissions changed after recovery preparation.")
    require(cluster.probe("/tmp", "postgres", cluster.admin, auth="none") == "ok",
            "Could not verify passwordless administrative socket access before the change.")
    candidate = ("# Engineering Orchestrator local PostgreSQL policy\n" + "\n".join(rules(cluster.admin)) + "\n").encode()
    before_load = cluster.sql("SELECT pg_conf_load_time();")
    reload_attempted = False
    try:
        replace_hba(cluster.hba, content, candidate)
        cluster.parsed_hba(13)
        require(cluster.hba.read_bytes() == candidate, "Staged authentication configuration changed before reload.")
        reload_attempted = True
        require(cluster.sql("SELECT pg_reload_conf();") == "t", "PostgreSQL did not accept the reload request.")
        for _ in range(4):
            if cluster.sql("SELECT pg_conf_load_time();") != before_load and cluster.active_hardening():
                print("OK hardened rules parsed and reloaded; administrative access and SCRAM challenges confirmed.")
                return
            time.sleep(0.25)
        raise Stop("Could not confirm the reload and administrative access.")
    except (Stop, OSError, ValueError, KeyboardInterrupt):
        try:
            current = cluster.hba.read_bytes()
            if current == candidate:
                replace_hba(cluster.hba, candidate, backup, metadata["mode"])
                if reload_attempted:
                    reload_using_ctl(cluster.tools["pg_ctl"], cluster.data)
            else:
                require(current == content, "Authentication file changed independently.")
        except (Stop, OSError):
            raise Stop("Hardening failed and automatic rollback could not be confirmed. Use the protected recovery procedure.") from None
        raise Stop("Hardening failed. The original trust configuration is on disk; verify the active rules before proceeding.") from None


def rollback(args):
    require(args in (["--check"], ["--restore", "CONFIRM_RESTORE"]),
            "Usage: rollback.py --check | --restore CONFIRM_RESTORE")
    directory = SOURCE.parent
    checked_path(directory.parent, directory=True, mode=0o700)
    metadata, backup = recovery_metadata(directory)
    pg_ctl = discover("pg_ctl")["pg_ctl"]
    if args == ["--check"]:
        print("OK recovery files, SHA-256 backup and PostgreSQL 17 pg_ctl verified.")
        return
    with operator_lock() as root:
        require(root / "postgresql-recovery" == directory, "Run rollback from its protected recovery directory.")
        metadata, backup = recovery_metadata(directory)
        path, data = Path(metadata["hba"]), Path(metadata["data"])
        checked_path(data, directory=True)
        require(path.parent == data and data.resolve() == data, "Unexpected recovery target.")
        checked_path(path)
        current = path.read_bytes()
        require(hba_state(current, metadata["admin"]) == "hardened" or current == backup,
                "Current authentication file differs from the expected policy and original backup. Review manually.")
        print("WARNING restoring the backup enables insecure trust authentication.", flush=True)
        if current != backup:
            replace_hba(path, current, backup, metadata["mode"])
        reload_using_ctl(pg_ctl, data)
        print("OK original file restored and PostgreSQL reload requested.")


def assert_sql(predicate):
    return "DO $guard$ BEGIN IF (" + predicate + ") IS DISTINCT FROM TRUE THEN " \
           "RAISE EXCEPTION 'security precondition changed'; END IF; END; $guard$;\n"


def transaction(body):
    return "BEGIN;\n" + LOCK_SQL + body + "\nCOMMIT;"


ROLE_NAMES = sql_list(ROLES)
ROLE_ATTRIBUTES = ",\n".join(
    f"('{name}', {str(login).lower()}, {limit})" for name, (login, limit) in ROLES.items())
MEMBERSHIPS = ",\n".join(f"('{owner}', '{migrator}')" for _, owner, migrator, _ in DATABASES)
ROLE_STATE = f"""
WITH expected(name, login, lim) AS (VALUES {ROLE_ATTRIBUTES}),
membership(owner_name, member_name) AS (VALUES {MEMBERSHIPS}),
actual AS (SELECT * FROM pg_authid WHERE rolname IN ({ROLE_NAMES})),
members AS (
    SELECT target.rolname::text, member.rolname::text,
           m.admin_option, m.inherit_option, m.set_option
    FROM pg_auth_members m JOIN pg_authid target ON target.oid = m.roleid
    JOIN pg_authid member ON member.oid = m.member
    WHERE target.rolname IN ({ROLE_NAMES}) OR member.rolname IN ({ROLE_NAMES})
)
SELECT CASE
    WHEN NOT EXISTS (SELECT FROM actual) THEN 'absent'
    WHEN (SELECT count(*) FROM actual) = 6
     AND NOT EXISTS (
       SELECT FROM actual a JOIN expected e ON e.name = a.rolname
       WHERE a.rolcanlogin <> e.login OR a.rolconnlimit <> e.lim
         OR a.rolsuper OR a.rolcreatedb OR a.rolcreaterole OR a.rolinherit
         OR a.rolreplication OR a.rolbypassrls OR a.rolvaliduntil IS NOT NULL
         OR (NOT e.login AND a.rolpassword IS NOT NULL))
     AND (SELECT count(*) FROM members) = 2
     AND NOT EXISTS (
       (SELECT owner_name, member_name, false, false, true FROM membership)
        EXCEPT SELECT * FROM members)
     AND NOT EXISTS (SELECT FROM pg_db_role_setting WHERE setrole IN (SELECT oid FROM actual))
    THEN 'configured' ELSE 'unexpected' END
"""


def require_active(cluster):
    require(auth_snapshot(cluster)[0] == "hardened" and cluster.active_hardening(),
            "Confirm active hardened authentication before configuring security state.")


def configure_roles(cluster):
    require_active(cluster)
    state = cluster.sql(ROLE_STATE)
    if state == "configured":
        print("OK all six roles and both memberships already match.")
        return
    require(state == "absent", "Unexpected role attributes, membership or partial role setup. Review manually.")
    sql = assert_sql(f"({ROLE_STATE}) = 'absent'")
    for role, (login, limit) in ROLES.items():
        sql += (f"CREATE ROLE {role} {'LOGIN' if login else 'NOLOGIN'} CONNECTION LIMIT {limit} "
                "NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;\n")
    for _, owner, migrator, _ in DATABASES:
        sql += f"GRANT {owner} TO {migrator} WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;\n"
    sql += assert_sql(f"({ROLE_STATE}) = 'configured'")
    cluster.sql(transaction(sql))
    print("OK six roles and two scoped memberships configured.")


CLEAN_DATABASE = """
NOT EXISTS (SELECT FROM pg_namespace WHERE nspname NOT IN
    ('public','pg_catalog','information_schema','pg_toast'))
AND NOT EXISTS (SELECT FROM pg_depend WHERE refclassid = 'pg_namespace'::regclass
    AND refobjid = (SELECT oid FROM pg_namespace WHERE nspname = 'public'))
AND NOT EXISTS (SELECT FROM pg_extension WHERE extname <> 'plpgsql')
AND NOT EXISTS (SELECT FROM pg_event_trigger)
AND NOT EXISTS (SELECT FROM pg_default_acl)
AND NOT EXISTS (SELECT FROM pg_largeobject_metadata)
AND NOT EXISTS (SELECT FROM pg_foreign_server)
AND NOT EXISTS (SELECT FROM pg_publication)
AND NOT EXISTS (SELECT FROM pg_subscription WHERE subdbid =
    (SELECT oid FROM pg_database WHERE datname = current_database()))
"""


def database_state_query(db, owner, migrator, runtime, admin, *, require_empty=True):
    # Require exact ACLs, including grantor and grant-option bits. Default ACLs
    # are expanded as PostgreSQL evaluates them.
    empty_condition = f"({CLEAN_DATABASE}) AND " if require_empty else ""
    pristine_case = f"""
  WHEN eligible AND owner = '{admin}' AND capacity IN (-1, 0) AND default_db_acl
     AND owner_schema = 2 AND schema_count = 3 AND public_schema = 1 THEN 'pristine'
""" if require_empty else ""
    return f"""
WITH d AS (SELECT * FROM pg_database WHERE datname = '{db}' AND datname = current_database()),
db_acl AS (
  SELECT coalesce(r.rolname::text, '') AS grantee_name, a.privilege_type, a.is_grantable, a.grantor
  FROM d CROSS JOIN LATERAL aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a
  LEFT JOIN pg_roles r ON r.oid = a.grantee
),
n AS (SELECT * FROM pg_namespace WHERE nspname = 'public'
       AND nspowner = 'pg_database_owner'::regrole),
schema_acl AS (
  SELECT a.grantee, a.privilege_type, a.is_grantable, a.grantor
  FROM n CROSS JOIN LATERAL aclexplode(coalesce(n.nspacl, acldefault('n', n.nspowner))) a
),
shape AS (
  SELECT
    {empty_condition}EXISTS (SELECT FROM n)
    AND NOT EXISTS (SELECT FROM pg_db_role_setting WHERE setdatabase = d.oid)
    AND d.datallowconn AND NOT d.datistemplate AS eligible,
    d.datconnlimit AS capacity, pg_get_userbyid(d.datdba) AS owner,
    (SELECT count(*) FROM db_acl) AS db_count,
    (SELECT count(*) FROM db_acl a WHERE a.grantor = d.datdba AND NOT a.is_grantable
      AND ((a.grantee_name = pg_get_userbyid(d.datdba) AND a.privilege_type IN ('CONNECT', 'CREATE', 'TEMPORARY'))
         OR (a.grantee_name IN ('{migrator}', '{runtime}') AND a.privilege_type = 'CONNECT'))) AS scoped,
    (SELECT count(*) FROM schema_acl a WHERE a.grantor = n.nspowner AND NOT a.is_grantable
      AND a.grantee = n.nspowner AND a.privilege_type IN ('CREATE', 'USAGE')) AS owner_schema,
    (SELECT count(*) FROM schema_acl) AS schema_count,
    (SELECT count(*) FROM schema_acl a WHERE a.grantor = n.nspowner AND NOT a.is_grantable
      AND a.grantee = 0 AND a.privilege_type = 'USAGE') AS public_schema,
    d.datacl IS NULL AS default_db_acl
  FROM d CROSS JOIN n
)
SELECT coalesce((SELECT CASE
  WHEN eligible AND owner = '{owner}' AND capacity = -1 AND db_count = 5 AND scoped = 5
     AND owner_schema = 2 AND schema_count = 2 THEN 'configured'
  {pristine_case}ELSE 'unexpected' END FROM shape), 'unexpected')
"""


def database_states(cluster, *, require_empty=True):
    names = cluster.json(f"""
        SELECT coalesce(json_agg(datname), '[]') FROM pg_database
        WHERE datname IN ({sql_list(row[0] for row in DATABASES)});
    """)
    return {
        row[0]: cluster.sql(database_state_query(*row, cluster.admin, require_empty=require_empty), row[0])
        if row[0] in names else "absent" for row in DATABASES
    }


def configure_databases(cluster, adopt):
    require_active(cluster)
    require(cluster.sql(ROLE_STATE) == "configured", "Configure and verify the managed roles first.")
    states = database_states(cluster)
    require(all(state in {"absent", "pristine", "configured"} for state in states.values()),
            "Unexpected database ownership, privileges or contents. Preserve both databases and review.")
    require(adopt or "pristine" not in states.values(),
            "An existing pristine database requires --adopt-empty CONFIRM_ADOPT_EMPTY.")
    for row in DATABASES:
        db, owner, migrator, runtime = row
        if states[db] == "configured":
            print(f"OK {db} already matches the expected empty database and ACLs.")
            continue
        if states[db] == "absent":
            cluster.sql(f"CREATE DATABASE {db} WITH TEMPLATE template0 CONNECTION LIMIT 0;")
        state_sql = database_state_query(*row, cluster.admin)
        body = assert_sql(f"({state_sql}) = 'pristine'") + f"""
            REVOKE ALL ON SCHEMA public FROM PUBLIC;
            ALTER DATABASE {db} OWNER TO {owner};
            REVOKE ALL ON DATABASE {db} FROM PUBLIC;
            GRANT CONNECT ON DATABASE {db} TO {migrator}, {runtime};
            ALTER DATABASE {db} CONNECTION LIMIT -1;
        """ + assert_sql(f"({state_sql}) = 'configured'")
        cluster.sql(transaction(body), db)
        print(f"OK {db} ownership and scoped privileges configured.")


def keychain_helper(root, install=False):
    require(platform.system() == "Darwin", "Credential operations require macOS Security.framework.")
    path = root / "postgresql-keychain"
    if not os.path.lexists(path):
        require(install, "The Keychain helper is missing. Follow the existing-credential procedure in the runbook.")
        compiler = shutil.which("swiftc")
        require(compiler, "Apple Swift compiler is required to build the Keychain helper.")
        with tempfile.TemporaryDirectory(prefix=".keychain-build-", dir=root) as directory:
            binary = Path(directory) / "helper"
            cache = Path(directory) / "cache"
            result = run([compiler, "-module-cache-path", cache, SOURCE.with_name("Keychain.swift"), "-o", binary],
                         env={**EXEC_ENV, "HOME": str(Path.home()), "CLANG_MODULE_CACHE_PATH": str(cache)}, timeout=90)
            require(result.returncode == 0, "The Swift Keychain helper failed to compile.")
            binary.chmod(0o700)
            os.link(binary, path)
        sync_directory(root)
    checked_path(path, mode=0o700)
    return path


def keychain_call(helper, operation, role, payload=None):
    return run([helper, operation, ACCOUNTS[role]], payload, timeout=8)


def read_native_password(role):
    service = "engineering-orchestrator.postgresql." + ACCOUNTS[role]
    try:
        result = run(["/usr/bin/security", "find-generic-password", "-a", role, "-s", service, "-w"],
                     timeout=20)
    except SubprocessTimeout:
        raise NativeCredentialFailure("Subprocess timeout") from None
    except SubprocessExecutionFailure:
        raise NativeCredentialFailure("Subprocess execution failure") from None

    # security returns OSStatus from the lookup. macOS exposes its low byte
    # as the process exit code, while Python reports signal exits as negative.
    if result.returncode < 0:
        raise NativeCredentialFailure("Subprocess execution failure")
    if result.returncode in (51, 36, 29):  # errSecAuthFailed, errSecInteractionNotAllowed/Required
        raise NativeCredentialFailure("Keychain access restriction")
    if result.returncode in (44, 28):  # errSecItemNotFound, errSecDataNotAvailable
        raise NativeCredentialFailure("Item unavailable")
    if result.returncode != 0 or result.stderr:
        raise NativeCredentialFailure("Other retrieval failure")

    password = result.stdout.removesuffix(b"\n")
    if not HEX_PASSWORD.fullmatch(password):
        raise NativeCredentialFailure("Unexpected output format")
    return password


def credential_reader(root, backend):
    """Return a read-only credential source. Backend selection is explicit."""
    require(backend in {"swift", "native"}, "Unknown credential retrieval backend.")
    helper = keychain_helper(root, install=True) if backend == "swift" else None
    if backend == "native":
        require(platform.system() == "Darwin", "Native credential retrieval requires macOS.")

    def retrieve(role):
        require(role in ACCOUNTS, "Unknown credential purpose.")
        if backend == "native":
            return read_native_password(role)
        result = keychain_call(helper, "get", role)
        return (result.stdout if result.returncode == 0 and not result.stderr
                and HEX_PASSWORD.fullmatch(result.stdout) else None)

    return retrieve


def read_passwords(helper):
    passwords = {}
    for role in ACCOUNTS:
        result = keychain_call(helper, "get", role)
        if result.returncode == 3 and not result.stdout and not result.stderr:
            passwords[role] = None
        else:
            require(result.returncode == 0 and not result.stderr and HEX_PASSWORD.fullmatch(result.stdout),
                    "A Keychain item is inaccessible, invalid, or requires interaction.")
            passwords[role] = result.stdout
    return passwords


def scram_verifier(password, salt):
    salted = hashlib.pbkdf2_hmac("sha256", password, salt, 4096)
    client = hmac.digest(salted, b"Client Key", "sha256")
    stored = hashlib.sha256(client).digest()
    server = hmac.digest(salted, b"Server Key", "sha256")
    salt64, stored64, server64 = (base64.b64encode(value).decode() for value in (salt, stored, server))
    return f"SCRAM-SHA-256$4096:{salt64}${stored64}:{server64}"


PASSWORD_STATE = f"""
SELECT CASE WHEN count(*) = 4 AND count(rolpassword) = 0 THEN 'absent'
            WHEN count(*) = 4 AND count(*) FILTER (WHERE rolpassword ~
                '^SCRAM-SHA-256[$]4096:[A-Za-z0-9+/]{{22}}==[$][A-Za-z0-9+/]{{43}}=:[A-Za-z0-9+/]{{43}}=$') = 4
                AND count(DISTINCT split_part(rolpassword, '$', 2)) = 4 THEN 'scram'
            ELSE 'unexpected' END
FROM pg_authid WHERE rolname IN ({sql_list(ACCOUNTS)})
"""

NO_SERVER_HOOKS = """
SELECT current_setting('shared_preload_libraries') = ''
   AND current_setting('session_preload_libraries') = ''
   AND current_setting('local_preload_libraries') = ''
"""


def check_passwords(cluster, passwords):
    return all(cluster.probe("/tmp", db, role, passwords[role], auth="scram-sha-256") == "ok"
               for db, _, migrator, runtime in DATABASES for role in (migrator, runtime))


def provision_credentials(cluster, root):
    require_active(cluster)
    require(cluster.sql(ROLE_STATE) == "configured"
            and set(database_states(cluster).values()) == {"configured"},
            "Both databases and all six roles must match the expected security configuration.")
    state = cluster.sql(PASSWORD_STATE)
    helper = keychain_helper(root, install=True)
    passwords = read_passwords(helper)
    existing = [password for password in passwords.values() if password is not None]
    if state == "scram" and len(existing) == 4:
        require(len(set(existing)) == 4 and check_passwords(cluster, passwords),
                "Existing credentials could not be verified. Preserve them and review the two stores.")
        print("OK all four existing independent Keychain credentials authenticate with SCRAM.")
        return
    require(state == "absent" and not existing,
            "Keychain and PostgreSQL credential state is partial or unexpected. Preserve both stores and review.")
    require(cluster.sql(NO_SERVER_HOOKS) == "t",
            "Server preload libraries can expose verifier statements. Review logging and auditing before proceeding.")
    passwords = {role: secrets.token_hex(32).encode() for role in ACCOUNTS}
    salts = {role: secrets.token_bytes(16) for role in ACCOUNTS}
    require(len(set(passwords.values())) == 4 and len(set(salts.values())) == 4,
            "Generated credential inputs were not independent. Retry from the empty state.")
    try:
        for role, password in passwords.items():
            result = keychain_call(helper, "add", role, password)
            require(result.returncode == 0 and not result.stdout and not result.stderr,
                    "The Keychain rejected a create-only write.")
        # Apply logging controls before sending any verifier. ON_ERROR_STOP prevents
        # psql from sending later statements if a safeguard or precondition fails.
        guarded = """
            SET LOCAL log_statement = 'none';
            SET LOCAL log_min_duration_statement = -1;
            SET LOCAL log_min_duration_sample = -1;
            SET LOCAL log_transaction_sample_rate = 0;
            SET LOCAL log_statement_sample_rate = 0;
            SET LOCAL log_duration = off;
            SET LOCAL log_statement_stats = off;
            SET LOCAL log_parser_stats = off;
            SET LOCAL log_planner_stats = off;
            SET LOCAL log_executor_stats = off;
            SET LOCAL log_min_error_statement = 'panic';
            SET LOCAL log_min_messages = 'panic';
            SET LOCAL debug_print_parse = off;
            SET LOCAL debug_print_rewritten = off;
            SET LOCAL debug_print_plan = off;
            SET LOCAL track_activities = off;
        """ + assert_sql(NO_SERVER_HOOKS) + assert_sql(f"({ROLE_STATE}) = 'configured'") \
            + assert_sql(f"({PASSWORD_STATE}) = 'absent'")
        for role, password in passwords.items():
            verifier = scram_verifier(password, salts[role])
            guarded += f"ALTER ROLE {role} PASSWORD {literal(verifier)};\n"
        guarded += assert_sql(f"({PASSWORD_STATE}) = 'scram'")
        cluster.sql(transaction(guarded))
        require(check_passwords(cluster, passwords), "Post-assignment authentication could not be confirmed.")
    except (Stop, OSError, ValueError, KeyboardInterrupt):
        raise Stop("Credential provisioning stopped. Keychain writes or the PostgreSQL commit may have succeeded. Preserve both stores and follow partial-failure recovery.") from None
    print("OK four credentials stored and assigned in one PostgreSQL transaction; SCRAM logins verified.")


# Compare selected metadata on either side of the probes without reading
# application rows or depending on any migration or application schema name.
OPERATIONAL_CATALOG = """
WITH namespaces AS (
    SELECT oid, nspname, nspowner, nspacl FROM pg_namespace
    WHERE nspname <> 'information_schema' AND left(nspname, 3) <> 'pg_'
), relations AS (
    SELECT c.oid, relnamespace, relname, relkind, relowner, relacl
    FROM pg_class c JOIN namespaces n ON n.oid = c.relnamespace
), attributes AS (
    SELECT attrelid, attnum, attname, atttypid, atttypmod, attnotnull, attacl
    FROM pg_attribute JOIN relations ON relations.oid = attrelid
    WHERE attnum > 0 AND NOT attisdropped
), routines AS (
    SELECT p.oid, pronamespace, proname, prokind, proowner, proargtypes, prorettype, proacl
    FROM pg_proc p JOIN namespaces n ON n.oid = p.pronamespace
), types AS (
    SELECT t.oid, typnamespace, typname, typtype, typowner, typacl
    FROM pg_type t JOIN namespaces n ON n.oid = t.typnamespace
)
SELECT CASE WHEN EXISTS (
    SELECT FROM pg_event_trigger
    WHERE evtenabled <> 'D' AND evtevent IN ('ddl_command_start', 'ddl_command_end')
      AND (evttags IS NULL OR evttags && ARRAY['CREATE SCHEMA', 'CREATE TABLE'])
) THEN 'ddl-trigger' ELSE encode(sha256(convert_to(json_build_array(
    (SELECT json_build_array(oid, datname, datdba, datacl, datconnlimit, datallowconn, datistemplate)
       FROM pg_database WHERE datname = current_database()),
    (SELECT json_agg(n ORDER BY n.oid) FROM namespaces n),
    (SELECT json_agg(r ORDER BY r.oid) FROM relations r),
    (SELECT json_agg(a ORDER BY a.attrelid, a.attnum) FROM attributes a),
    (SELECT json_agg(p ORDER BY p.oid) FROM routines p),
    (SELECT json_agg(t ORDER BY t.oid) FROM types t),
    (SELECT json_agg(d ORDER BY d.oid) FROM pg_default_acl d)
)::text, 'UTF8')), 'hex') END;
"""


def catalog_fingerprint(cluster, db, *, ddl_probe=True):
    query = OPERATIONAL_CATALOG if ddl_probe else OPERATIONAL_CATALOG.replace(
        "CASE WHEN EXISTS (", "CASE WHEN FALSE AND EXISTS (", 1)
    fingerprint = cluster.sql(query, db)
    require(fingerprint != "ddl-trigger", "An enabled DDL event trigger can intercept a security probe.")
    require(re.fullmatch(r"[0-9a-f]{64}", fingerprint),
            "Could not establish the selected operational catalog fingerprint.")
    return fingerprint


def probe_objects_absent(cluster, db, name):
    return cluster.sql(f"""
        SELECT NOT EXISTS (SELECT FROM pg_namespace WHERE nspname = {literal(name)})
           AND NOT EXISTS (SELECT FROM pg_class WHERE relname = {literal(name)});
    """, db) == "t"


def verification_plan(cluster, passwords, baselines=None, test_mutations_only=False):
    checks = []
    probe_names = {}
    for role in ACCOUNTS:
        checks.append(("Keychain retrieval", role, lambda r=role: bool(passwords[r])))
    checks.append(("Credential independence", "all login roles",
                   lambda: None not in passwords.values() and len(set(passwords.values())) == 4))
    for db, owner, migrator, runtime in DATABASES:
        other_db, other_owner, _, _ = next(row for row in DATABASES if row[0] != db)
        for role in (migrator, runtime):
            for host, transport in zip(HOSTS, ("socket", "IPv4", "IPv6")):
                checks.append(("SCRAM login", f"{role} {transport}",
                               lambda d=db, r=role, h=host: bool(passwords[r]) and
                               cluster.probe(h, d, r, passwords[r], auth="scram-sha-256") == "ok"))
            wrong = secrets.token_hex(32).encode()
            while wrong in passwords.values():
                wrong = secrets.token_hex(32).encode()
            checks.append(("Incorrect password", role, lambda d=db, r=role, w=wrong:
                           cluster.probe("127.0.0.1", d, r, w) == "password"))
            checks.append(("Missing password", role, lambda d=db, r=role:
                           cluster.probe("127.0.0.1", d, r) == "missing"))
            checks.append(("Cross-environment rejection", role, lambda d=other_db, r=role:
                           bool(passwords[r]) and cluster.probe("127.0.0.1", d, r, passwords[r]) == "hba"))

        probe_name = "orchestrator_probe_" + secrets.token_hex(12)
        probe_names[db] = probe_name
        if test_mutations_only and db == DATABASES[0][0]:
            # The milestone connection to production is observational. These replace
            # the rollback-only DDL probes with effective privilege checks.
            for category, label, predicate in (
                ("Runtime restrictions", "schema creation denied", f"NOT has_database_privilege('{runtime}', current_database(), 'CREATE')"),
                ("Runtime restrictions", "temporary table creation denied", f"NOT has_database_privilege('{runtime}', current_database(), 'TEMP')"),
                ("Runtime restrictions", "owner assumption denied", f"NOT pg_has_role('{runtime}', '{owner}', 'SET')"),
                ("Migration privileges", "owner assumption", f"pg_has_role('{migrator}', '{owner}', 'SET')"),
                ("Migration privileges", "owner schema creation privilege", f"has_database_privilege('{owner}', current_database(), 'CREATE')"),
                ("Migration privileges", "other owner assumption denied", f"NOT pg_has_role('{migrator}', '{other_owner}', 'SET')"),
            ):
                checks.append((category, f"production {label}", lambda d=db, sql=predicate:
                               cluster.sql(f"BEGIN READ ONLY; SELECT {sql}; ROLLBACK;", d) == "t"))
            continue
        for label, operation in (
            ("schema creation denied", f"CREATE SCHEMA {probe_name};"),
            ("temporary table creation denied", f"CREATE TEMP TABLE {probe_name} (id int);"),
            ("owner assumption denied", f"SET LOCAL ROLE {owner};"),
        ):
            checks.append(("Runtime restrictions", f"{runtime} {label}",
                           lambda d=db, r=runtime, sql=operation:
                           bool(passwords[r]) and cluster.probe("/tmp", d, r, passwords[r],
                               f"BEGIN; {sql} ROLLBACK;", "scram-sha-256") == "denied"))

        for label, operation, expected in (
            ("owner assumption", f"SET LOCAL ROLE {owner};", "ok"),
            ("transactional schema creation", f"SET LOCAL ROLE {owner}; CREATE SCHEMA {probe_name};", "ok"),
            ("other owner assumption denied", f"SET LOCAL ROLE {other_owner};", "denied"),
        ):
            checks.append(("Migration privileges", f"{migrator} {label}",
                           lambda d=db, r=migrator, sql=operation, e=expected:
                           bool(passwords[r]) and cluster.probe("/tmp", d, r, passwords[r],
                               f"BEGIN; {sql} ROLLBACK;", "scram-sha-256") == e))

    for host, transport, expected, auth in zip(HOSTS, ("socket", "IPv4", "IPv6"),
                                               ("ok", "hba", "hba"), ("none", "any", "any")):
        checks.append(("Administrative access", transport, lambda h=host, e=expected, a=auth:
                       cluster.probe(h, "postgres", cluster.admin, auth=a) == e))
    for db, name in probe_names.items():
        if baselines is None:
            checks.append(("Database cleanliness", db, lambda d=db:
                           cluster.sql(f"SELECT ({CLEAN_DATABASE});", d) == "t"))
        else:
            checks.append(("Probe objects absent", db, lambda d=db, n=name:
                           probe_objects_absent(cluster, d, n)))
            checks.append(("Selected catalog unchanged", db, lambda d=db:
                           catalog_fingerprint(cluster, d,
                               ddl_probe=not test_mutations_only or d != DATABASES[0][0]) == baselines[d]))
    return checks


def verify_security(cluster, root, mode="provisioning", backend="swift"):
    status, _ = security_verification(cluster, root, mode, backend)
    return status


def security_verification(cluster, root, mode, backend, test_mutations_only=False):
    require(mode in {"provisioning", "operational"}, "Unknown security verification mode.")
    require(auth_snapshot(cluster)[0] == "hardened",
            "Expected hardened authentication on disk before running security verification.")
    provisioning = mode == "provisioning"
    require(cluster.sql(ROLE_STATE) == "configured"
            and set(database_states(cluster, require_empty=provisioning).values()) == {"configured"},
            "Verification requires the expected empty databases and role/ACL state." if provisioning else
            "Operational verification requires both managed databases and the expected role/ACL state.")
    baselines = None if provisioning else {
        db: catalog_fingerprint(cluster, db, ddl_probe=not test_mutations_only or db != DATABASES[0][0])
        for db, *_ in DATABASES
    }
    retrieve = credential_reader(root, backend)
    passwords = {}
    retrieval_failures = {}
    for role in ACCOUNTS:
        try:
            passwords[role] = retrieve(role)
        except NativeCredentialFailure as error:
            passwords[role] = None
            retrieval_failures[role] = str(error)
        except Stop:
            passwords[role] = None
    checks = verification_plan(cluster, passwords, baselines, test_mutations_only)
    passed = 0
    for category, label, check in checks:
        try:
            ok = bool(check())
        except (Stop, OSError, ValueError):
            ok = False
        passed += int(ok)
        if category == "Keychain retrieval" and label in retrieval_failures:
            label += f" · {retrieval_failures[label]}"
        print(f"{'PASS' if ok else 'FAIL'} {category} · {label}", flush=True)
    print(f"Security verification: {passed} passed, {len(checks) - passed} failed, 0 skipped.")
    return int(passed != len(checks)), passwords


def production_snapshot(cluster):
    database = DATABASES[0][0]
    catalog = catalog_fingerprint(cluster, database, ddl_probe=False)
    has_history = cluster.sql(
        "BEGIN READ ONLY; SELECT to_regclass('metadata.schema_migrations') IS NOT NULL; ROLLBACK;", database)
    require(has_history in {"t", "f"}, "Could not inspect production migration metadata.")
    history = None
    if has_history == "t":
        history = cluster.sql("""
            BEGIN READ ONLY;
            SELECT encode(sha256(convert_to(COALESCE(json_agg(m ORDER BY migration_id)::text, '[]'), 'UTF8')), 'hex')
            FROM metadata.schema_migrations m;
            ROLLBACK;
        """, database)
        require(re.fullmatch(r"[0-9a-f]{64}", history), "Could not fingerprint production migration metadata.")
    return catalog, history


MILESTONE_AUTHORISATION = "CONFIRM_TEST_MIGRATION_AND_FIXTURES"
MILESTONE_TEST = ("--live-test", "--environment", "test", "--authorize", MILESTONE_AUTHORISATION)
MILESTONE_CHECKS = (
    b"migration_preflight", b"test_migration", b"migration_checksums", b"runtime_privileges",
    b"fixture_isolation", b"repository_roundtrip", b"idempotency_and_concurrency", b"atomic_finalisation",
    b"quota_history", b"transaction_rollback", b"fixture_cleanup",
)
MILESTONE_SUCCESS = b"LIVE persistence: 11 passed, 0 failed, 0 skipped."
MILESTONE_DIAGNOSTIC = re.compile(
    rb"LIVE diagnostic ([a-z_]+) ([A-Za-z]+) "
    rb"(postgresql|timeout|connection_or_driver|cancelled|data_mapping|transaction|assertion_or_state|migration) "
    rb"(-|08000|08001|08003|08004|08006|08P01|22003|22007|22008|22021|22023|22P02|23502|23503|23505|23514|"
    rb"25006|25P02|28000|28P01|40001|40P01|42601|42501|42702|42703|42804|42883|42P01|42P10|42P18|55P03|57014|57P01) "
    rb"(commit_uncertain|cleanup_uncertain|no_uncertain_commit_reported)\Z"
)
MILESTONE_OPERATIONS = frozenset(b"""
    LoadMigrationCatalog ReadCredentialsAsync PlanMigrations CheckPreflightAsync ApplyMigrations
    ValidateMigrations CheckPrivilegesAsync CheckIsolationAsync CheckIdentityIsolationAsync CleanupAsync SessionDisposal
    RegisterTaskAsync RegisterProjectAsync CreateExecutionAsync GetExecutionAsync ReadExecutionHistoryAsync
    RejectStartWithoutAttemptAsync StartExecutionAsync FinishExecutionAsync ReadStageHistoryAsync
    AppendQuotaObservationAsync ReadQuotaHistoryAsync InsertSequenceLimitAsync CheckRollbackAsync
""".split())


def milestone_record(line):
    diagnostic = MILESTONE_DIAGNOSTIC.fullmatch(line)
    if diagnostic:
        check, operation, *_ = diagnostic.groups()
        return check in (*MILESTONE_CHECKS, b"session_disposal") and operation in MILESTONE_OPERATIONS
    return re.fullmatch(
        rb"LIVE (?:PASS|FAIL|SKIP) [a-z_]+|LIVE fixture [0-9a-f]{32}|"
        rb"LIVE persistence: [0-9]+ passed, [0-9]+ failed, [0-9]+ skipped\.", line) is not None


def milestone_artifact():
    repo = SOURCE.parents[2]
    dotnet = shutil.which("dotnet")
    require(dotnet, ".NET 10 is required. Run the milestone offline verification first.")
    env = {**EXEC_ENV, "HOME": str(Path.home())}
    version = run([dotnet, "--version"], env=env)
    require(version.returncode == 0 and re.fullmatch(rb"10\.0\.[0-9]+\n?", version.stdout),
            "The milestone requires .NET 10.")
    project = repo / "tests/Orchestrator.Persistence.Tests/Orchestrator.Persistence.Tests.csproj"
    build = run([dotnet, "build", project, "--no-restore", "--disable-build-servers", "-m:1",
                 "-p:UseSharedCompilation=false", "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"], env=env, timeout=120)
    require(build.returncode == 0, "The live harness could not build. Run the milestone offline verification first.")
    dll = project.parent / "bin/Debug/net10.0/Orchestrator.Persistence.Tests.dll"
    migrations = repo / "src/Orchestrator.Persistence.PostgreSql/Migrations/Sql"
    require(dll.is_file(), "The live harness artifact is unavailable.")
    initial = hashlib.sha256((migrations / "1__initial_schemas.sql").read_bytes()).hexdigest()
    require(initial == "da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8",
            "Migration 1 failed immutable source verification.")
    checksum = hashlib.sha256((migrations / "2__execution_persistence.sql").read_bytes()).hexdigest()
    require(checksum == "6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021",
            "Migration 2 failed immutable source verification.")
    return [dotnet, dll, *MILESTONE_TEST, "--migration-checksum", checksum], env


def verify_milestone(cluster, root, artifact, backend):
    before = None
    final = "FAIL"
    try:
        before = production_snapshot(cluster)
        require(cluster.sql("SELECT NOT EXISTS (SELECT FROM pg_event_trigger WHERE evtenabled <> 'D');",
                            DATABASES[1][0]) == "t", "Enabled test DDL triggers require operator review.")
        status, passwords = security_verification(cluster, root, "operational", backend, test_mutations_only=True)
        require(status == 0, "Operational security acceptance failed. Test migration and persistence checks were not run.")
        command, env = artifact
        result = run(command, passwords["orchestrator_test_migrator"] + passwords["orchestrator_test"],
                     env, timeout=240, keep_timeout_output=True)
        # Relay only fixed-shape harness records, never driver/subprocess output.
        records = [line for line in result.stdout.splitlines() if milestone_record(line)]
        for line in records:
            print(line.decode("ascii"), flush=True)
        if not any(line.startswith(b"LIVE persistence:") for line in records):
            print("Live persistence summary unavailable.", flush=True)
        check_records = [line for line in records if line.startswith((b"LIVE PASS ", b"LIVE FAIL ", b"LIVE SKIP "))]
        summaries = [line for line in records if line.startswith(b"LIVE persistence:")]
        require(result.returncode == 0 and check_records == [b"LIVE PASS " + check for check in MILESTONE_CHECKS]
                and summaries == [MILESTONE_SUCCESS] and not any(line.startswith(b"LIVE diagnostic ") for line in records),
                "Test persistence acceptance did not finish successfully. Preserve the sanitised report and inspect state before any repeat.")
        final = "PASS"
    finally:
        unchanged = False
        try:
            if before is not None:
                unchanged = production_snapshot(cluster) == before
        finally:
            comparison = "SKIP" if before is None else "PASS" if unchanged else "FAIL"
            print(f"{comparison} Production catalog and migration metadata comparison.", flush=True)
            print(f"Milestone A live acceptance: {final if unchanged else 'FAIL'}.", flush=True)
        if before is not None:
            require(unchanged, "Production metadata equality could not be confirmed.")
    return 0


def inspect(cluster):
    state, _ = auth_snapshot(cluster)
    roles = cluster.sql(ROLE_STATE)
    print("OK PostgreSQL 17, OS-matched socket administrator and expected local server settings.")
    print(f"Authentication file: {state}; managed roles: {roles if roles in ('absent', 'configured') else 'unexpected'}.")
    passwords = cluster.sql(PASSWORD_STATE) if roles == "configured" else "unchecked"
    if roles == "configured":
        label = passwords if passwords in {"absent", "scram"} else "unexpected"
        print(f"PostgreSQL verifier state: {label}.")
    states = database_states(cluster)
    for name, value in states.items():
        print(f"{name}: {value if value in ('absent', 'pristine', 'configured') else 'unexpected'}.")
    require(roles in {"absent", "configured"} and "unexpected" not in states.values()
            and passwords in {"unchecked", "absent", "scram"},
            "Existing cluster state requires operator review.")


def main(args):
    if SOURCE.name == "rollback.py":
        rollback(args)
        return 0
    if len(args) == 7 and args[0] == "_probe":
        # The operator process owns the file until this worker exits.
        inherited = os.environ.get("PGPASSFILE")
        require(inherited and Path(inherited).is_absolute(), "The probe requires a protected password file.")
        password_file = Path(inherited)
        checked_path(password_file.parent, directory=True, mode=0o700)
        require(checked_path(password_file, mode=0o600).st_size == 0,
                "The probe requires an empty password file.")
        print(libpq_probe(*args[1:]))
        return 0
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("inspect", "prepare-recovery", "configure-roles", "provision-credentials"):
        commands.add_parser(name)
    verifier = commands.add_parser("verify-security")
    verifier.add_argument("--mode", choices=["provisioning", "operational"], default="provisioning")
    verifier.add_argument("--credential-backend", choices=["swift", "native"], default="swift")
    milestone = commands.add_parser("verify-milestone", allow_abbrev=False)
    milestone.add_argument("--environment", choices=["test"], required=True)
    milestone.add_argument("--authorize", choices=[MILESTONE_AUTHORISATION], required=True)
    milestone.add_argument("--credential-backend", choices=["native"], required=True)
    commands.add_parser("configure-databases").add_argument("--adopt-empty", choices=["CONFIRM_ADOPT_EMPTY"])
    commands.add_parser("harden-authentication").add_argument(
        "--apply", choices=["CONFIRM_AUTHENTICATION_CHANGE"], required=True)
    options = parser.parse_args(args)
    require(os.getuid() != 0 and os.getuid() == os.geteuid(), "Run as the PostgreSQL service owner without sudo.")
    artifact = milestone_artifact() if options.command == "verify-milestone" else None
    with postgres_environment() as pg_env:
        if options.command == "inspect":
            inspect(Cluster(pg_env))
            return 0
        with operator_lock() as root:
            cluster = Cluster(pg_env)
            if options.command == "prepare-recovery":
                prepare_recovery(cluster, root)
            elif options.command == "harden-authentication":
                harden(cluster, root)
            elif options.command == "configure-roles":
                configure_roles(cluster)
            elif options.command == "configure-databases":
                configure_databases(cluster, options.adopt_empty is not None)
            elif options.command == "provision-credentials":
                provision_credentials(cluster, root)
            elif options.command == "verify-security":
                return verify_security(cluster, root, options.mode, options.credential_backend)
            elif options.command == "verify-milestone":
                return verify_milestone(cluster, root, artifact, options.credential_backend)
    return 0


if __name__ == "__main__":
    try:
        # File creation and all subprocesses inherit a private umask and no core dumps.
        os.umask(0o077)
        resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
        sys.exit(main(sys.argv[1:]))
    except Stop as error:
        print(f"ERROR: {error}", file=sys.stderr)
        sys.exit(1)
    except (OSError, ValueError, KeyError, TypeError, KeyboardInterrupt):
        print("ERROR: Operation failed or was interrupted. Review protected state before retrying.", file=sys.stderr)
        sys.exit(1)
