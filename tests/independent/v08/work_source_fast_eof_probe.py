"""Repeat complete pinned GitHub source reads against prompt TLS response closure."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[3]
FIXTURE = Path(__file__).with_name('remote_scm_fixture.py')
PROJECT = ROOT / 'tests/independent/governance/work-source-invocation/SourceInvocation.csproj'
ROUNDS = 100


def require(condition, reason):
    if not condition:
        raise SystemExit('FAIL ' + reason)


def main():
    require(sys.platform == 'darwin', 'macOS Network.framework fixture required')
    tools = {name: shutil.which(name) for name in ('git', 'openssl', 'dotnet')}
    require(all(tools.values()), 'required local tool missing')
    with tempfile.TemporaryDirectory(prefix='v08-fast-eof-', dir='/private/tmp') as temporary:
        local = Path(temporary)
        with (local / 'fixture.log').open('wb') as server_log:
            server = subprocess.Popen([sys.executable, '-I', '-B', str(FIXTURE), '--cleanup',
                '--git', str(Path(tools['git']).resolve()), '--openssl', str(Path(tools['openssl']).resolve())],
                cwd=local, env={'HOME': str(local), 'PATH': os.defpath},
                stdout=server_log, stderr=subprocess.STDOUT)
            try:
                endpoint = local / 'endpoint-at03.json'
                for _ in range(300):
                    if endpoint.is_file():
                        break
                    require(server.poll() is None, 'fixture exited before readiness')
                    time.sleep(.05)
                require(endpoint.is_file(), 'fixture readiness deadline')
                peer = json.loads(endpoint.read_bytes())
                state = Path(peer['state'])
                current = json.loads(state.read_bytes())
                current['issuePermission'] = 'read'
                require('delayWorkSource' not in current, 'fixture must reply without an added delay')
                state.write_text(json.dumps(current))
                selection = local / 'selection.json'
                selection.write_text(json.dumps(dict(version=1, origin=peer['uri'],
                    certificatePath=peer['cert'], certificateSha256=peer['pin'])))
                issue = local / 'issue.json'
                issue.write_text(json.dumps(peer['workSourceIssue']))
                command = [tools['dotnet'], 'run', '--project', str(PROJECT), '--no-restore',
                    '-p:NuGetAudit=false', '--', 'v08-stress', str(selection),
                    hashlib.sha256(selection.read_bytes()).hexdigest(), peer['workSourceCredential'],
                    str(issue), str(ROUNDS)]
                env = {**os.environ, 'DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK': '1',
                       'CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_FILE': str(selection)}
                result = subprocess.run(command, cwd=ROOT, env=env, capture_output=True,
                                        text=True, timeout=180)
                requests = Path(peer['requests']).read_text().splitlines()
                successful = (result.returncode == 0 and
                    f'V08 complete TLS source/observe rounds: {ROUNDS} passed' in result.stdout and
                    len(requests) == 6 * ROUNDS)
                if not successful:
                    markers = [line for line in result.stderr.splitlines()
                               if re.fullmatch(r'V08 source read failure \[(?:io|transport|deadline|authority|uncertain)\].', line)]
                    print(json.dumps(dict(exit=result.returncode, requests=len(requests),
                                          safeMarkers=markers), sort_keys=True))
                require(successful, 'complete fast TLS source/observation sequence')
                print(f'PASS {ROUNDS} complete pinned Network.framework TLS rounds, {len(requests)} GETs, no failed reads')
                current['shortWorkSourceResponse'] = True
                state.write_text(json.dumps(current))
                truncated = subprocess.run([*command[:-1], '1', 'expect-unavailable'], cwd=ROOT,
                    env=env, capture_output=True, text=True, timeout=45)
                after = Path(peer['requests']).read_text().splitlines()
                require(truncated.returncode == 0 and
                    'V08 truncated TLS source response withheld' in truncated.stdout and
                    len(after) == len(requests) + 1,
                    'truncated TLS response must withhold the source page without retry')
                print('PASS truncated response withheld after one repository GET, with no retry')
            finally:
                if server.poll() is None:
                    server.terminate()
                try:
                    server.wait(timeout=12)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait(timeout=8)
                require(server.returncode == 0, 'disposable fixture cleanup')


if __name__ == '__main__':
    main()
