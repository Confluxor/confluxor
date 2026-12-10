#!/usr/bin/env python3
"""Rehearse immutable portable migration 1035 and cutoff restore using disposable PostgreSQL 17."""
import argparse
from contextlib import contextmanager
import hashlib
import json
from pathlib import Path
import secrets
import subprocess
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[3]
DATABASE = 'v07_recovery_test'
OWNER = 'v07_recovery_owner'
MIGRATOR = 'v07_recovery_migrator'
RUNTIME = 'v07_recovery_runtime'
STREAM = '10000000-0000-0000-0000-000000000007'


def docker(*args, data=None):
    return subprocess.run(['docker', *args], input=data, capture_output=True, timeout=100)


def require(result, label, expected=0):
    if result.returncode != expected:
        # SQL and tool messages may contain fixture data. Report only the phase and exit.
        raise RuntimeError(f'{label}: expected exit {expected}, got {result.returncode}')
    return result.stdout


@contextmanager
def postgres(previous, candidate, stage):
    name = 'confluxor-v07-schema-' + uuid.uuid4().hex
    require(docker('run', '-d', '--pull=never', '--network=none', '--name', name,
                   '-v', f'{previous}:/previous:ro', '-v', f'{candidate}:/candidate:ro',
                   '-v', f'{stage}:/fixture:ro', '-e', 'POSTGRES_PASSWORD_FILE=/fixture/postgres',
                   '-e', 'POSTGRES_INITDB_ARGS=--auth-local=peer --auth-host=scram-sha-256',
                   'postgres:17', '-c', 'listen_addresses=127.0.0.1'), 'start disposable PostgreSQL')
    try:
        for _ in range(80):
            if docker('exec', '--user=postgres', name, 'pg_isready', '-q', '-h', '127.0.0.1').returncode == 0:
                break
            time.sleep(0.25)
        else:
            raise RuntimeError('disposable PostgreSQL did not become ready')
        yield name
    finally:
        require(docker('rm', '-fv', name), 'remove owned fixture and anonymous volume')


def sql(name, statement, database=DATABASE, expected=0):
    return require(docker('exec', '-i', '--user=postgres', name, 'psql', '-XAtq',
                          '-d', database, '-v', 'ON_ERROR_STOP=1', data=statement.encode()),
                   'fixture SQL', expected).decode().strip()


def provision(name):
    migrator, runtime = secrets.token_hex(32), secrets.token_hex(32)
    sql(name, f"""
        CREATE ROLE {OWNER} NOLOGIN NOINHERIT;
        CREATE ROLE {MIGRATOR} LOGIN NOINHERIT CONNECTION LIMIT 3 PASSWORD '{migrator}';
        CREATE ROLE {RUNTIME} LOGIN NOINHERIT CONNECTION LIMIT 10 PASSWORD '{runtime}';
        GRANT {OWNER} TO {MIGRATOR} WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
        CREATE DATABASE {DATABASE} OWNER {OWNER} TEMPLATE template0;
        SET ROLE {OWNER};
        REVOKE ALL ON DATABASE {DATABASE} FROM PUBLIC;
        GRANT CONNECT ON DATABASE {DATABASE} TO {MIGRATOR}, {RUNTIME};
        """, 'postgres')
    sql(name, f'SET ROLE {OWNER}; REVOKE ALL ON SCHEMA public FROM PUBLIC;')
    return migrator, runtime


def migration(name, tool, password, *options):
    reference = 'ORCHESTRIX_SECRET_TEST_MIGRATION' if tool == 'previous' else 'CONFLUXOR_SECRET_TEST_MIGRATION'
    return docker('exec', '-i', '--user=postgres', name, 'sh', '-ec',
                  f'IFS= read -r {reference}; export {reference}; exec "$@"', 'fixture',
                  f'/{tool}/DatabaseOperations', 'migrate', f'/fixture/{tool}.json', *options,
                  '--environment', 'test', data=(password + '\n').encode())


def catalog(name):
    return sql(name, "SELECT migration_id || ':' || checksum FROM metadata.schema_migrations ORDER BY migration_id")


def evidence(name):
    query = "SELECT sequence || ':' || state FROM observability.{} ORDER BY sequence"
    return tuple(sql(name, query.format(table)) for table in ('operational_events', 'governance_archive'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('previous', type=Path)
    parser.add_argument('candidate', type=Path)
    args = parser.parse_args()
    previous, candidate = args.previous.resolve(strict=True), args.candidate.resolve(strict=True)
    for path in (previous, candidate):
        if not (path/'DatabaseOperations').is_file():
            raise RuntimeError('Self-contained Linux ARM64 DatabaseOperations artifact required')
    with tempfile.TemporaryDirectory(prefix='confluxor-v07-schema-', dir='/private/tmp') as scratch:
        stage = Path(scratch) / 'fixture'
        stage.mkdir(mode=0o755)
        # The Docker mount need only admit traversal for the PostgreSQL test identity.
        # Its random bootstrap password is used only by the container entrypoint.
        (stage/'postgres').write_text(secrets.token_hex(32) + '\n')
        (stage/'postgres').chmod(0o444)
        config = json.loads((ROOT/'docs/deployment/examples/portable-postgresql-test.json').read_text())
        database = config['database']
        database.update(identity='custom', customIdentity={
            'production': dict(database='v07_unused',owner='v07_unused_owner',migrator='v07_unused_migrator',runtime='v07_unused_runtime'),
            'test':dict(database=DATABASE,owner=OWNER,migrator=MIGRATOR,runtime=RUNTIME),
        })
        for connection in database['connections']:
            connection['port'] = 5432
        candidate_config = json.dumps(config)
        (stage/'candidate.json').write_text(candidate_config)
        (stage/'previous.json').write_text(candidate_config.replace('CONFLUXOR_SECRET_', 'ORCHESTRIX_SECRET_'))
        for name in ('candidate.json', 'previous.json'):
            (stage/name).chmod(0o444)
        with postgres(previous, candidate, stage) as source:
            migrator, runtime = provision(source)
            require(migration(source,'previous',migrator,'apply','--allow-migration'), 'apply historical portable lineage')
            before = catalog(source)
            assert len(before.splitlines()) == 34 and before.splitlines()[-1].startswith('1034:')
            sql(source, f"INSERT INTO observability.operational_streams VALUES ('{STREAM}',1); "
                        "INSERT INTO observability.operational_events "
                        "(workspace_id,sequence,schema_version,kind,state,observed_at) "
                        f"VALUES ('{STREAM}',1,1,'security-decision',1,now());")
            assert evidence(source) == ('1:1', '1:1')
            dump = require(docker('exec','--user=postgres',source,'pg_dump','-Fc','-d',DATABASE), 'capture prior cutoff')
            digest = hashlib.sha256(dump).hexdigest()

            denied = migration(source,'candidate',migrator,'apply')
            assert denied.returncode == 2 and catalog(source) == before and evidence(source) == ('1:1','1:1')
            print('PASS refused migration keeps the historical schema and evidence')

            applied = require(migration(source,'candidate',migrator,'apply','--allow-migration'), 'apply existing 1035')
            assert [entry['Id'] for entry in json.loads(applied)['committed']] == [1035]
            assert catalog(source).splitlines()[:-1] == before.splitlines()
            assert evidence(source) == ('1:1','1:1')
            sql(source, f"UPDATE observability.operational_streams SET last_sequence=2 WHERE workspace_id='{STREAM}'; "
                        "INSERT INTO observability.operational_events "
                        "(workspace_id,sequence,schema_version,kind,state,observed_at) "
                        f"VALUES ('{STREAM}',2,1,'security-decision',13,now());")
            assert evidence(source) == ('1:1\n2:13','1:1\n2:13')
            refused = migration(source,'previous',migrator,'validate')
            assert refused.returncode == 1 and json.loads(refused.stderr)['error'] in {'Drift', 'UnexpectedInfrastructure'}
            assert evidence(source) == ('1:1\n2:13','1:1\n2:13')
            print(f'PASS 1035 retained prior evidence and historical validation refused newer schema (exit {refused.returncode})')

            with postgres(previous, candidate, stage) as restored:
                replacement_migrator, replacement_runtime = provision(restored)
                assert migrator != replacement_migrator and runtime != replacement_runtime
                assert hashlib.sha256(dump).hexdigest() == digest
                require(docker('exec','-i','--user=postgres',restored,'pg_restore',
                               '--single-transaction','--exit-on-error','-d',DATABASE,data=dump), 'isolate prior backup restore')
                require(migration(restored,'previous',replacement_migrator,'validate'), 'validate restored lineage')
                old = migration(restored,'previous',migrator,'validate')
                assert old.returncode == 1 and json.loads(old.stderr)['error'] == 'Authentication'
                assert catalog(restored) == before and evidence(restored) == ('1:1','1:1')
                assert evidence(source) == ('1:1\n2:13','1:1\n2:13')
                print('PASS isolated restore preserved exact cutoff and independent upgraded evidence; prior credentials were denied')


if __name__ == '__main__':
    main()
