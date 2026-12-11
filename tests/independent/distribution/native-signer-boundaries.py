#!/usr/bin/env python3
"""Exercise native command refusals without invoking user presence or AppKit."""
import argparse
import base64
import os
from pathlib import Path
import subprocess
import tempfile


def refuse(binary, arguments, expected, body=b""):
    result = subprocess.run([binary, *arguments], input=body, capture_output=True, timeout=5, check=False)
    assert result.returncode == expected, (binary.name, arguments[0], result.returncode)
    assert result.stdout == b""
    assert result.stderr.count(b"\n") == 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("signer", type=Path)
    parser.add_argument("portal", type=Path)
    options = parser.parse_args()
    signer, portal = options.signer.resolve(), options.portal.resolve()
    frame = base64.urlsafe_b64encode(bytes(32)).rstrip(b"=") + b"\n"
    with tempfile.TemporaryDirectory(prefix="confluxor-native-refusals-", dir="/private/tmp") as workspace:
        root = Path(workspace)
        key = root / "identity-key"
        variants = (b"", frame[:-1], frame + b"\n", frame[:-1] + b"\r\n",
                    frame[:-2] + b"B\n", b"!" + frame[1:], b"A" * 4096 + b"\n")
        for variant in variants:
            refuse(signer, ["sign", key, "session"], 2, variant)
        refuse(signer, ["sign", key, "publish"], 2, frame)
        print("PASS signer rejects malformed, noncanonical, oversized and out-of-purpose requests before authorization")

        refuse(signer, ["sign", root / "unrecognized", "session"], 3, frame)
        refuse(signer, ["sign", key, "session"], 3, frame)
        refuse(signer, ["enroll", key], 3)
        assert not key.exists()
        print("PASS signer rejects all operations in untrusted filesystem custody without creating a key")

        error_inputs = (
            "http://127.0.0.1:8443/", "https://localhost:8443/", "https://127.0.0.2:8443/",
            "https://example.invalid:8443/", "https://user@127.0.0.1:8443/",
            "https://127.0.0.1:8443/console", "https://127.0.0.1:8443/#fragment",
            "https://127.0.0.1:443/", "https://127.0.0.1:08443/",
            "https://127.0.0.1:8443/",  # This case reaches custody and refuses the foreign path.
        )
        foreign_anchor = root / "management-ca.pem"
        foreign_anchor.write_text("untrusted fixture", encoding="ascii")
        os.chmod(foreign_anchor, 0o600)
        for origin in error_inputs:
            refuse(portal, [origin, foreign_anchor], 2)
        print("PASS native portal rejects noncanonical origins and foreign anchors without opening a window")


if __name__ == "__main__":
    main()
