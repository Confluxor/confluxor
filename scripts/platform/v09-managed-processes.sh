#!/bin/bash
# Sourced by the managed source acceptance journey and its Bash 3.2 control tests.

stop_worker() {
    [ -n "$worker_pid" ] || return 0
    if kill -0 "$worker_pid" 2>/dev/null; then
        kill -TERM "$worker_pid" || return 1
        for ((i=0;i<12;i++)); do
            kill -0 "$worker_pid" 2>/dev/null || break
            sleep 1
        done
        if kill -0 "$worker_pid" 2>/dev/null; then return 1; fi
    fi
    wait "$worker_pid" 2>/dev/null || true
    worker_pid=
}
finish() {
    local rc=$? listed owner state preserve=no
    trap - EXIT
    if ! stop_worker; then rc=1; preserve=yes; fi
    if [ -n "$scm_pid" ]; then
        if kill -0 "$scm_pid" 2>/dev/null; then kill -TERM "$scm_pid" || rc=1; fi
        wait "$scm_pid" || rc=1
    fi
    if [ -n "$container" ]; then
        if owner=$(docker inspect --format '{{ index .Config.Labels "org.confluxor.v09-capacity" }}' "$container" \
            2> "$receipt/container-custody.stderr") && [ "$owner" = "$name" ]; then
            docker logs "$container" > "$receipt/db-before-shutdown.log" 2>&1 || true
            if [ "$rc" -ne 0 ] && [ "$preserve" = no ]; then
                state=$(docker inspect --format '{{.State.Status}}' "$container" 2> "$receipt/container-state.stderr") || state=unknown
                case "$state" in
                    created) ;;
                    running)
                        if ! docker exec "$container" pg_dump -Fc -U postgres -d orchestrix_test \
                            > "$receipt/failed-database.dump" 2> "$receipt/failed-database-backup.log" ||
                            [ ! -s "$receipt/failed-database.dump" ] ||
                            ! COPYFILE_DISABLE=1 /usr/bin/tar -C "$root" -cf "$receipt/failed-artifacts.tar" artifacts; then
                            preserve=yes
                        fi
                        ;;
                    *) preserve=yes ;;
                esac
            fi
            if [ "$preserve" = yes ]; then
                printf 'Retained %s because shutdown or failure backup was unconfirmed.\n' "$container" > "$receipt/container-retained.log"
            elif docker stop --timeout 10 "$container" > "$receipt/container-stop.log" 2> "$receipt/container-stop.stderr"; then
                docker logs "$container" > "$receipt/db.log" 2>&1 || rc=1
                docker rm -v "$container" > "$receipt/container-remove.log" 2> "$receipt/container-remove.stderr" || rc=1
                if listed=$(docker ps -a --no-trunc --filter "id=$container" --format '{{.ID}}' 2> "$receipt/container-absence.stderr") &&
                    [ -z "$listed" ]; then
                    printf '%s absent\n' "$container" > "$receipt/container-absence.log"
                else
                    rc=1
                fi
            else
                rc=1
            fi
        else
            rc=1
        fi
    fi
    printf '%s\n' "$rc" > "$receipt/procedure.exit"
    printf 'Evidence: %s\n' "$receipt"
    exit "$rc"
}
launch() {
    local phase=$1 source_pin fixture_pin sources source_token build_pin capacity_pin
    case "$phase" in baseline|source|execution) ;; *) fail 'Unknown disposable Worker phase.' ;; esac
    set --
    if [ "$phase" = source ] || [ "$phase" = execution ]; then
        source_pin=$(pin "$root/profiles.json") || fail 'Could not pin profile policy.'
        fixture_pin=$(pin "$root/work-source-fixture.json") || fail 'Could not pin work-source fixture.'
        sources=$(cat "$root/work-sources.json") || fail 'Could not read work-source bindings.'
        source_token=$(python3 -I -B -c 'import json,sys; from pathlib import Path; print(Path(json.load(open(sys.argv[1]))["workSourceCredential"]).read_text().strip())' "$root/peer/endpoint-at03.json") ||
            fail 'Could not read the disposable source credential.'
        [ -n "$source_token" ] || fail 'Disposable source credential is empty.'
        build_pin=$(pin "$root/managed-build.json") || fail 'Could not pin managed Build policy.'
        set -- "CONFLUXOR_MANAGEMENT_WORK_SOURCE_TLS_BACKEND=platform" \
               "CONFLUXOR_MANAGEMENT_PROFILE_POLICY_FILE=$root/profiles.json" \
               "CONFLUXOR_MANAGEMENT_PROFILE_POLICY_SHA256=${source_pin}" \
               "CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_FILE=$root/work-source-fixture.json" \
               "CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_SHA256=${fixture_pin}" \
               "CONFLUXOR_MANAGEMENT_WORK_SOURCES=$sources" \
               "CONFLUXOR_WORK_SOURCE_TOKEN_V09=$source_token" \
               "CONFLUXOR_MANAGEMENT_REMOTE_SOURCE_POLICY_DIR=$root/policies" \
               "CONFLUXOR_MANAGEMENT_LOCAL_SOURCE_ARTIFACT_DIR=$root/artifacts" \
               "CONFLUXOR_MANAGEMENT_LOCAL_BUILD_FILE=$root/managed-build.json" \
               "CONFLUXOR_MANAGEMENT_LOCAL_BUILD_SHA256=${build_pin}"
    fi
    local admission=disabled dispatch=disabled
    case "$phase" in
        source) admission=enabled ;;
        execution)
            admission=enabled
            dispatch=enabled
            capacity_pin=$(pin "$root/capacity.json") || fail 'Could not pin managed compute provisioning.'
            set -- "$@" "CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_FILE=$root/capacity.json" \
                "CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_SHA256=$capacity_pin" \
                "CONFLUXOR_MANAGEMENT_ENGINEERING_WORKERS=2"
            ;;
    esac
    [ -z "$(port_pid "$worker_port")" ] || fail 'Unexpected disposable Worker listener.'
    /usr/bin/env -i HOME="$HOME" PATH=/usr/bin:/bin \
     CONFLUXOR_MANAGEMENT_CREDENTIAL_BACKEND=stdin CONFLUXOR_MANAGEMENT_PORT="$worker_port" CONFLUXOR_MANAGEMENT_MIN_TLS=1.2 \
     CONFLUXOR_MANAGEMENT_CERT_PEM="$root/worker-tls/management.pem" CONFLUXOR_MANAGEMENT_KEY_PEM="$root/worker-tls/management.key" \
     CONFLUXOR_MANAGEMENT_STATE_DIR="$root/state" CONFLUXOR_MANAGEMENT_WORKSPACES=enabled \
     CONFLUXOR_MANAGEMENT_ADMISSION="$admission" CONFLUXOR_MANAGEMENT_DISPATCH="$dispatch" CONFLUXOR_MANAGEMENT_PUBLICATION=disabled \
     CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID="$deployment" \
     CONFLUXOR_MANAGEMENT_CLARIFICATION_DB=portable-test-tls CONFLUXOR_MANAGEMENT_DB_HOST=127.0.0.1 CONFLUXOR_MANAGEMENT_DB_PORT="$dbport" \
     CONFLUXOR_MANAGEMENT_DB_CA_FILE="$root/tls/server.crt" CONFLUXOR_MANAGEMENT_DB_SECRET_DIRECTORY="$root/runtime" \
     CONFLUXOR_MANAGEMENT_IDENTITY_FILE="$fixture/worker-identity.json" CONFLUXOR_MANAGEMENT_ENGINEERING_FILE="$root/catalog.json" \
     CONFLUXOR_MANAGEMENT_ENGINEERING_PROJECTS=shared-only CONFLUXOR_MANAGEMENT_PORTAL=disabled \
     "$@" "$worker" manage < "$root/worker.frames" > "$receipt/$phase.worker.log" 2>&1 &
    worker_pid=$!
    printf '%s\n' "$worker_pid" > "$receipt/$phase.pid"
}
await_ready() {
    for ((i=0;i<20;i++)); do
        kill -0 "$worker_pid" 2>/dev/null || return 1
        if [ "$(port_pid "$worker_port")" = "$worker_pid" ] &&
           /usr/bin/curl -q --noproxy '*' --fail --silent --max-time 3 --cacert "$root/worker-tls/management-ca.pem" \
              "https://127.0.0.1:$worker_port/health/ready" >/dev/null; then return 0; fi
        sleep 1
    done
    return 1
}
