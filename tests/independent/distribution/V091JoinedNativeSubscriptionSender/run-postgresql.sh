#!/bin/bash
set -euo pipefail
umask 077

if [[ $# != 3 || $1 != /* || $2 != /* || $3 != /* || ! -d $2 || -L $2 || ! -f $3 || -n $(ls -A "$2") ]]; then
    printf 'Supply PostgreSQL 17 bin, a new private evidence directory and the absolute probe assembly path.\n' >&2
    exit 2
fi
bin=$1
evidence=$2
probe=$3
repo=$(cd "$(dirname "$0")/../../../.." && pwd -P)
custody=${CONFLUXOR_ENGINEERING_CUSTODY:?Persistent private engineering custody is required}
python3 -I -B "$repo/scripts/engineering_custody.py" --root "$custody" --path "$evidence"
for tool in initdb pg_ctl postgres psql; do [[ -x "$bin/$tool" ]] || exit 77; done
for tool in dotnet openssl python3; do command -v "$tool" >/dev/null || exit 77; done
"$bin/postgres" --version > "$evidence/postgres-version.txt"
grep -Eq 'PostgreSQL\) 17\.' "$evidence/postgres-version.txt" || exit 77
openssl version > "$evidence/openssl-version.txt"

data="$evidence/cluster"
tls="$evidence/tls"
mkdir -m 700 "$tls"
password=$(openssl rand -hex 24)
printf '%s\n' "$password" > "$tls/initial-password"
"$bin/initdb" -D "$data" -U postgres -A scram-sha-256 --encoding=UTF8 --locale=C     --pwfile="$tls/initial-password" > "$evidence/initdb.log" 2>&1
rm "$tls/initial-password"
openssl req -x509 -newkey rsa:2048 -nodes -keyout "$tls/root.key" -out "$tls/root.crt"     -days 1 -subj '/CN=Joined disposable PostgreSQL CA'     -addext 'basicConstraints=critical,CA:TRUE,pathlen:0' -addext 'keyUsage=critical,keyCertSign,cRLSign'     > "$evidence/tls-generation.log" 2>&1
openssl req -new -newkey rsa:2048 -nodes -keyout "$tls/leaf.key" -out "$tls/leaf.csr" -subj '/CN=127.0.0.1'     >> "$evidence/tls-generation.log" 2>&1
cat > "$tls/leaf-extensions" <<'EXT'
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
subjectAltName=IP:127.0.0.1
EXT
openssl x509 -req -in "$tls/leaf.csr" -CA "$tls/root.crt" -CAkey "$tls/root.key" -set_serial 1     -days 1 -extfile "$tls/leaf-extensions" -out "$tls/leaf.crt" >> "$evidence/tls-generation.log" 2>&1
openssl verify -CAfile "$tls/root.crt" -verify_ip 127.0.0.1 "$tls/leaf.crt" > "$evidence/tls-verification.log" 2>&1
port=$(python3 -I -B - <<'PY'
from socket import socket
with socket() as listener:
    listener.bind(("127.0.0.1", 0))
    print(listener.getsockname()[1])
PY
)
printf '%s\n' "$port" > "$evidence/postgres-port.txt"
cat >> "$data/postgresql.conf" <<CONF
listen_addresses = '127.0.0.1'
port = $port
unix_socket_directories = ''
ssl = on
ssl_cert_file = '$tls/leaf.crt'
ssl_key_file = '$tls/leaf.key'
ssl_min_protocol_version = 'TLSv1.3'
ssl_max_protocol_version = 'TLSv1.3'
log_connections = on
CONF

started=no
cleanup() {
    local result=$?
    trap - EXIT
    if [[ $started == yes ]]; then
        if ! "$bin/pg_ctl" -D "$data" -w stop -m fast > "$evidence/stop-postgres.log" 2>&1; then
            exit 1
        fi
        local status=0
        "$bin/pg_ctl" -D "$data" status > "$evidence/postgres-stopped.log" 2>&1 || status=$?
        [[ $status == 3 ]] || exit 1
    fi
    exit "$result"
}
trap cleanup EXIT
# Reconcile even a failed start acknowledgement against the exact private data directory.
started=yes
if ! "$bin/pg_ctl" -D "$data" -l "$evidence/postgres.log" -w start > "$evidence/start-postgres.log" 2>&1; then
    if [[ ! -e "$data/postmaster.pid" ]]; then started=no; fi
    exit 1
fi

export PGHOST=127.0.0.1 PGPORT="$port" PGUSER=postgres PGPASSWORD="$password"
export PGSSLMODE=verify-full PGSSLROOTCERT="$tls/root.crt"
"$bin/psql" -X -d postgres -v ON_ERROR_STOP=1 > "$evidence/create-roles.log" 2>&1 <<SQL
CREATE ROLE orchestrix_test_owner NOLOGIN NOINHERIT;
CREATE ROLE orchestrix_test_migrator LOGIN NOINHERIT CONNECTION LIMIT 3 PASSWORD '$password';
CREATE ROLE orchestrix_test LOGIN NOINHERIT CONNECTION LIMIT 10 PASSWORD '$password';
GRANT orchestrix_test_owner TO orchestrix_test_migrator WITH INHERIT FALSE, SET TRUE;
CREATE DATABASE orchestrix_test OWNER orchestrix_test_owner;
SET ROLE orchestrix_test_owner;
REVOKE ALL ON DATABASE orchestrix_test FROM PUBLIC;
GRANT CONNECT ON DATABASE orchestrix_test TO orchestrix_test_migrator, orchestrix_test;
SQL
"$bin/psql" -X -d orchestrix_test -v ON_ERROR_STOP=1     -c 'SET ROLE orchestrix_test_owner; REVOKE ALL ON SCHEMA public FROM PUBLIC;' >> "$evidence/create-roles.log" 2>&1
unset PGHOST PGPORT PGUSER PGPASSWORD PGSSLMODE PGSSLROOTCERT
printf '%s\n' "$password" | dotnet "$probe" "$port" "$tls/root.crt" "$evidence/postgres.log"
