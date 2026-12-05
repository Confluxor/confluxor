"""Private loopback OTLP test recipient for the installed observability benchmark."""
from collections import Counter
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import secrets
import ssl
import threading
import time
import uuid


class OperationalReceiver:
    def __init__(self, case):
        self.key = secrets.token_hex(24)
        self.destination = str(uuid.uuid4())
        self.workspace = case.workspace
        self.ids = Counter()
        self.spans = 0
        self.errors = []
        self.mode = "healthy"
        self.delays = 0
        self.failures = 0
        self.lock = threading.Lock()
        receiver = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def read_body(self):
                limit = 4 * 1024 * 1024
                if self.headers.get("Transfer-Encoding", "").lower() != "chunked":
                    length = int(self.headers["Content-Length"])
                    if not 0 < length <= limit:
                        raise ValueError("invalid length")
                    return self.rfile.read(length)
                data = bytearray()
                while True:
                    size = int(self.rfile.readline(32).strip(), 16)
                    if size == 0:
                        self.rfile.readline(128)
                        return data
                    if size < 0 or len(data) + size > limit:
                        raise ValueError("chunk exceeds limit")
                    data.extend(self.rfile.read(size))
                    if self.rfile.read(2) != b"\r\n":
                        raise ValueError("bad chunk delimiter")

            def do_POST(self):
                try:
                    if self.headers.get("Authorization") != "Bearer " + receiver.key:
                        self.send_error(401)
                        return
                    payload = json.loads(self.read_body())
                    with receiver.lock:
                        mode = receiver.mode
                        if mode == "outage":
                            receiver.failures += 1
                            self.send_error(503)
                            return
                        if mode == "slow":
                            receiver.delays += 1
                    if mode == "slow":
                        time.sleep(.2)
                    if self.path == "/v1/logs":
                        ids = []
                        for resource in payload["resourceLogs"]:
                            for scope in resource["scopeLogs"]:
                                for event in scope["logRecords"]:
                                    attrs = {v["key"]:v["value"] for v in event["attributes"]}
                                    if attrs["orchestrix.workspace"]["stringValue"] != receiver.workspace:
                                        raise ValueError("wrong workspace")
                                    ids.append(int(attrs["orchestrix.event.sequence"]["stringValue"]))
                        with receiver.lock:
                            receiver.ids.update(ids)
                    elif self.path == "/v1/traces":
                        count = sum(len(scope["spans"]) for r in payload["resourceSpans"] for scope in r["scopeSpans"])
                        with receiver.lock:
                            receiver.spans += count
                    else:
                        self.send_error(404)
                        return
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", "2")
                    self.end_headers()
                    self.wfile.write(b"{}")
                except (KeyError, TypeError, ValueError) as error:
                    with receiver.lock:
                        receiver.errors.append(type(error).__name__)
                    self.send_error(400)

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        case.addCleanup(self.server.server_close)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(case.tls_cert, case.tls_key)
        self.server.socket = context.wrap_socket(self.server.socket, server_side=True)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        case.addCleanup(self.stop_thread)
        self.config = {"workspace":case.workspace, "destination":self.destination,
                       "endpoint":f"https://127.0.0.1:{self.server.server_port}/",
                       "loopbackTrustRootPem":str(case.tls_cert)}

    def stop_thread(self):
        self.server.shutdown()
        self.thread.join(timeout=3)
        if self.thread.is_alive():
            raise RuntimeError("Loopback receiver thread did not stop")

    def current(self):
        with self.lock:
            return set(self.ids), sum(self.ids.values()), self.spans

    def set_mode(self, mode):
        with self.lock:
            self.mode = mode
