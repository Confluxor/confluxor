#!/usr/bin/env python3
"""Exercise the installed interactive CLI's native identity wire contract with synthetic TLS."""
import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import pty
import ssl
import subprocess
import tempfile
from threading import Thread


def verify(cli):
    endpoint = '/api/v1/local-identity'
    token = 'fixture-local-credential'
    requests = []

    class Identity(BaseHTTPRequestHandler):
        protocol_version = 'HTTP/1.1'

        def reply(self, value):
            body = json.dumps(value).encode()
            self.send_response(200)
            self.send_header('Content-Type', 'application/json')
            self.send_header('Content-Length', str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            requests.append(('GET', self.path))
            self.reply({'available': True})

        def do_POST(self):
            size = int(self.headers['Content-Length'])
            data = json.loads(self.rfile.read(size))
            requests.append(('POST', self.path, self.headers.get_content_type(), data))
            self.reply({'accessToken': token, 'expiresIn': 600 if data['purpose'] == 'session' else 60})

        def do_DELETE(self):
            requests.append(('DELETE', self.path, self.headers.get('Authorization') == 'Bearer ' + token))
            self.send_response(204)
            self.end_headers()

        def log_message(self, *unused):
            pass

    with tempfile.TemporaryDirectory(prefix='confluxor-native-cli-') as work:
        cert, key = Path(work) / 'cert.pem', Path(work) / 'key.pem'
        subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1',
                        '-subj', '/CN=fixture', '-addext', 'subjectAltName=IP:127.0.0.1',
                        '-keyout', key, '-out', cert], check=True, capture_output=True, timeout=10)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(cert, key)
        with ThreadingHTTPServer(('127.0.0.1', 0), Identity) as server:
            server.socket = context.wrap_socket(server.socket, server_side=True)
            thread = Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                origin = f'https://127.0.0.1:{server.server_port}/'
                base = [cli, '--loopback-ca', cert, 'local-login']
                assert subprocess.run([*base, origin], input='', capture_output=True,
                                      text=True, timeout=10).returncode == 2
                terminal([*base, origin.replace('127.0.0.1', 'localhost')], 'exit', 2)
                assert not requests
                print('PASS redirected input and a noncanonical loopback origin are denied')
                for purpose, command in (('session', 'logout'), ('bootstrap', 'exit'), ('exception', 'logout')):
                    args = [] if purpose == 'session' else ['--owner', purpose]
                    terminal([*base, origin, *args], command, 0)
                    assert requests == [('GET', endpoint), ('POST', endpoint, 'application/json', {'purpose': purpose}),
                                        ('DELETE', endpoint, True)]
                    requests.clear()
                print('PASS secure loopback login, separate purposes, and withdrawal on logout and exit')
            finally:
                server.shutdown()
                thread.join()


def terminal(args, command, expected):
    master, tty = pty.openpty()
    try:
        with subprocess.Popen(args, stdin=tty, stdout=tty, stderr=tty) as process:
            os.write(master, (command + '\n').encode())
            try:
                assert process.wait(timeout=15) == expected
            except subprocess.TimeoutExpired:
                process.kill()
                raise
    finally:
        os.close(tty)
        os.close(master)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('cli', type=Path)
    verify(parser.parse_args().cli.resolve(strict=True))
