"""Rehearse strict native TLS readiness with the same fixture authority and host."""
import hashlib
from pathlib import Path
import socket
import ssl
import subprocess
import tempfile
import threading


def openssl(*args, cwd):
    subprocess.run(["openssl", *args], cwd=cwd, check=True, capture_output=True, timeout=8)


def connect(scratch, leaf, host):
    served = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    served.load_cert_chain(scratch / leaf, scratch / "server.key")
    client = ssl.create_default_context(cafile=scratch / "authority.pem")
    client.verify_flags |= ssl.VERIFY_X509_STRICT
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        listener.listen(1)
        listener.settimeout(5)
        failures = []

        def handshake():
            try:
                raw, _ = listener.accept()
                with raw:
                    raw.settimeout(4)
                    with served.wrap_socket(raw, server_side=True) as peer:
                        peer.sendall(b"ready")
            except ssl.SSLError:
                pass
            except OSError as error:
                failures.append(error)

        worker = threading.Thread(target=handshake)
        worker.start()
        try:
            with socket.create_connection(listener.getsockname(), timeout=4) as raw:
                with client.wrap_socket(raw, server_hostname=host) as peer:
                    pin = hashlib.sha256(peer.getpeercert(binary_form=True)).hexdigest()
                    assert pin == hashlib.sha256(ssl.PEM_cert_to_DER_cert((scratch / leaf).read_text())).hexdigest()
                    assert peer.makefile("rb").read(5) == b"ready"
                    return None
        except ssl.SSLCertVerificationError as error:
            return error.verify_code
        finally:
            worker.join()
            assert not failures


def main():
    with tempfile.TemporaryDirectory(prefix="v09-strict-listener-") as directory:
        scratch = Path(directory)
        openssl("req", "-new", "-x509", "-newkey", "rsa:2048", "-nodes",
                "-keyout", "authority.key", "-out", "authority.pem", "-days", "1", "-subj", "/CN=V09 offline CA",
                "-addext", "basicConstraints=critical,CA:TRUE,pathlen:0",
                "-addext", "keyUsage=critical,keyCertSign,cRLSign",
                "-addext", "subjectKeyIdentifier=hash", cwd=scratch)
        openssl("req", "-new", "-newkey", "rsa:2048", "-nodes", "-keyout", "server.key",
                "-out", "server.csr", "-subj", "/CN=127.0.0.1", cwd=scratch)
        base = ("[listener]\nbasicConstraints=critical,CA:false\n"
                "keyUsage=critical,digitalSignature,keyEncipherment\nextendedKeyUsage=serverAuth\n"
                "subjectAltName=IP:127.0.0.1\n")
        for name, serial, authority in (("incomplete", "1", "none"), ("complete", "2", "keyid:always")):
            (scratch / "leaf.cnf").write_text(base + "subjectKeyIdentifier=hash\nauthorityKeyIdentifier=" + authority + "\n")
            openssl("x509", "-req", "-in", "server.csr", "-CA", "authority.pem", "-CAkey", "authority.key",
                    "-days", "1", "-set_serial", serial, "-extfile", "leaf.cnf", "-extensions", "listener",
                    "-out", name + ".pem", cwd=scratch)
        assert connect(scratch, "incomplete.pem", "127.0.0.1") == 85
        print("PASS Strict listener readiness rejects an otherwise matching leaf without authority key identifier")
        assert connect(scratch, "complete.pem", "127.0.0.1") is None
        print("PASS Same-key reissue under unchanged trust passes real strict TLS at the pinned loopback address")
        assert connect(scratch, "complete.pem", "127.0.0.2") == 64
        print("PASS The corrected loopback certificate still refuses the wrong address")


if __name__ == "__main__":
    main()
