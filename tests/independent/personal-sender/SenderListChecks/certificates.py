"""Make disposable issuers, a server chain and partitioned DER lists."""
from pathlib import Path
import shlex
import shutil
import subprocess
import sys


def make(folder, openssl, large=False):
    def run(*args):
        command = [str(openssl), *args]
        result = subprocess.run(command, cwd=folder, capture_output=True)
        if result.returncode:
            sys.exit(f"{shlex.join(command)}\n{result.stderr.decode(errors='replace').rstrip()}")

    for name in ("root", "issuer", "other"):
        (folder / name).mkdir()
        (folder / name / "index").touch()
        (folder / name / "serial").write_text("1000\n")
        (folder / name / "number").write_text("1000\n")
        (folder / (name + ".ini")).write_text(f"""[req]
distinguished_name=name
[name]
[ca]
default_ca=local
[local]
database={name}/index
serial={name}/serial
crlnumber={name}/number
new_certs_dir={name}
certificate={name}.pem
private_key={name}.key
default_md=sha256
default_days=2
default_crl_days=1
policy=policy
[policy]
commonName=supplied
[intermediate]
basicConstraints=critical,CA:TRUE
keyUsage=critical,keyCertSign,cRLSign
subjectKeyIdentifier=hash
authorityKeyIdentifier=keyid
[server]
basicConstraints=critical,CA:FALSE
subjectAltName=DNS:api.openai.com
extendedKeyUsage=serverAuth
crlDistributionPoints=URI:http://example.invalid/part
[part]
issuingDistributionPoint=critical,@correct
[correct]
fullname=URI:http://example.invalid/part
[wrong]
issuingDistributionPoint=critical,@different
[different]
fullname=URI:http://example.invalid/different
""")

    def request(name, subject, *extra):
        run("req", "-config", "root.ini", "-new", "-newkey", "ec", "-pkeyopt", "ec_paramgen_curve:P-256",
            "-nodes", "-keyout", name + ".key", "-subj", "/CN=" + subject, *extra)

    for name, subject in (("root", "Root"), ("other", "Issuer")):
        request(name, subject, "-x509", "-days", "2", "-out", name + ".pem",
                "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign")
    run("x509", "-in", "root.pem", "-outform", "DER", "-out", "root.der")
    for name, subject, ca, profile in (("issuer", "Issuer", "root", "intermediate"),
                                       ("leaf", "api.openai.com", "issuer", "server")):
        request(name, subject, "-out", name + ".csr")
        run("ca", "-batch", "-notext", "-config", ca + ".ini", "-extensions", profile,
            "-in", name + ".csr", "-out", name + ".pem")
    (folder / "chain.pem").write_bytes((folder / "leaf.pem").read_bytes() + (folder / "issuer.pem").read_bytes())

    def crl(ca, output, *options):
        run("ca", "-config", ca + ".ini", "-gencrl", "-out", "list.pem", *options)
        run("crl", "-in", "list.pem", "-outform", "DER", "-out", output + ".der")

    crl("root", "base")
    crl("root", "replacement")
    crl("issuer", "good", "-crlexts", "part")
    crl("issuer", "expired", "-crlexts", "part", "-crl_lastupdate", "20000101000000Z", "-crl_nextupdate", "20000102000000Z")
    crl("issuer", "future", "-crlexts", "part", "-crl_lastupdate", "20510101000000Z", "-crl_nextupdate", "20510102000000Z")
    crl("issuer", "different", "-crlexts", "wrong")
    crl("other", "foreign", "-crlexts", "part")
    run("ca", "-config", "issuer.ini", "-revoke", "leaf.pem")
    crl("issuer", "revoked", "-crlexts", "part")
    if large:
        (folder / "root/index").write_text("".join(
            f"R\t490101000000Z\t200101000000Z\t{i:06X}\tunknown\t/CN=test{i}\n" for i in range(6000)))
        crl("root", "large")


if __name__ == "__main__":
    openssl = shutil.which("openssl")
    if not openssl:
        sys.exit("openssl not found on PATH")
    make(Path(sys.argv[1]), openssl, large=True)
