#!/bin/bash
set -euo pipefail
umask 077
[[ "$#" == 2 && "$1" == /* && "$2" == /* && -f "$2" ]] || {
    printf 'Supply a fresh private absolute evidence directory and the built absolute probe DLL path.\n' >&2
    exit 2
}
evidence=$1
probe=$2
[[ -d "$evidence" && ! -L "$evidence" && -z $(ls -A "$evidence") ]] || exit 2
for tool in docker dotnet openssl; do command -v "$tool" >/dev/null || exit 77; done
cert=$(/usr/bin/mktemp -d "$evidence/tls.XXXXXXXX")
container=
close_fixture() {
    local result=$?
    if [[ -n "$container" ]] && docker inspect -f '{{ index .Config.Labels "org.confluxor.provisioning-fixture" }}' "$container" 2>/dev/null | grep -qx "$name"; then
        docker logs "$container" > "$evidence/last-postgres.log" 2>&1 || true
        docker stop --timeout 10 "$container" >> "$evidence/docker-cleanup.log" 2>&1 || return 1
        docker rm -v "$container" >> "$evidence/docker-cleanup.log" 2>&1 || return 1
        if docker inspect "$container" >/dev/null 2>&1; then return 1; fi
    elif [[ -n "$container" ]]; then return 1
    fi
    exit "$result"
}
trap 'close_fixture || exit 1' EXIT
uid=$(/usr/bin/id -u)
name="confluxor-v09-provisioning-$uid-$(/usr/bin/uuidgen | tr '[:upper:]' '[:lower:]')"
password=$(/usr/bin/openssl rand -hex 24)
/usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -keyout "$cert/server.key" -out "$cert/server.crt"     -days 1 -subj '/CN=127.0.0.1' -addext 'subjectAltName=IP:127.0.0.1' > "$evidence/tls-gen.log" 2>&1
image=$(docker image inspect --format '{{.Id}}' postgres:17) || exit 77
printf '%s\n' "$image" > "$evidence/postgres-image.txt"
container=$(docker create --pull never --name "$name" --label "org.confluxor.provisioning-fixture=$name"     -e "POSTGRES_PASSWORD=$password" -p 127.0.0.1::5432 --entrypoint /bin/sh "$image" -ec '
      chown postgres:postgres /tmp/v09-pg.key /tmp/v09-pg.crt
      chmod 600 /tmp/v09-pg.key
      exec docker-entrypoint.sh postgres -c ssl=on -c ssl_cert_file=/tmp/v09-pg.crt -c ssl_key_file=/tmp/v09-pg.key')
docker cp "$cert/server.crt" "$container:/tmp/v09-pg.crt"
docker cp "$cert/server.key" "$container:/tmp/v09-pg.key"
docker start "$container" >/dev/null
for wait_count in $(seq 1 24); do
    if docker exec "$container" pg_isready -h 127.0.0.1 -U postgres >/dev/null 2>&1; then
        ready=yes
        break
    fi
    sleep 1
done
[[ "${ready:-no}" == yes ]] || { docker logs "$container" > "$evidence/postgres.log" 2>&1; exit 1; }
port=$(docker port "$container" 5432/tcp | sed -nE 's/^127\.0\.0\.1:([0-9]+)$/\1/p')
[[ "$port" =~ ^[0-9]+$ ]]
docker exec -i "$container" psql -U postgres -d postgres -v ON_ERROR_STOP=1 > "$evidence/create-roles.log" 2>&1 <<SQL
CREATE ROLE orchestrix_test_owner NOLOGIN NOINHERIT;
CREATE ROLE orchestrix_test_migrator LOGIN NOINHERIT CONNECTION LIMIT 3 PASSWORD '$password';
CREATE ROLE orchestrix_test LOGIN NOINHERIT CONNECTION LIMIT 10 PASSWORD '$password';
GRANT orchestrix_test_owner TO orchestrix_test_migrator WITH INHERIT FALSE, SET TRUE;
CREATE DATABASE orchestrix_test OWNER orchestrix_test_owner;
SET ROLE orchestrix_test_owner;
REVOKE ALL ON DATABASE orchestrix_test FROM PUBLIC;
GRANT CONNECT ON DATABASE orchestrix_test TO orchestrix_test_migrator, orchestrix_test;
SQL
docker exec "$container" psql -U postgres -d orchestrix_test -v ON_ERROR_STOP=1     -c 'SET ROLE orchestrix_test_owner; REVOKE ALL ON SCHEMA public FROM PUBLIC;' >> "$evidence/create-roles.log" 2>&1
printf '%s\n' "$password" | dotnet "$probe" "$port" "$cert/server.crt"
