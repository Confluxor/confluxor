"""Protect or recover a quiesced archive using the OpenSSL CMS recovery profile."""
import argparse
from contextlib import ExitStack
import hashlib
import hmac
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile


PROFILE = "cms-rsa-oaep-sha256-aes256gcm-v1"


def private_parent(path):
    parent = path.parent
    if not path.is_absolute() or parent != parent.resolve(strict=True):
        raise ValueError("use absolute paths without redirected parents")
    info = parent.stat()
    if info.st_uid != os.getuid() or info.st_mode & 0o077:
        raise ValueError("provide an owner-only working directory")
    # A writable non-sticky ancestor can replace an otherwise private child.
    for ancestor in parent.parents:
        directory = ancestor.stat()
        if directory.st_uid not in (0, os.getuid()) or (
                directory.st_mode & 0o022 and not directory.st_mode & stat.S_ISVTX):
            raise ValueError("archive parent can be replaced by another identity")
    return parent


def private_input(path, *, single_link=False):
    private_parent(path)
    file = os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb")
    info = os.fstat(file.fileno())
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or info.st_mode & 0o077
            or single_link and info.st_nlink != 1):
        file.close()
        raise ValueError("input requires a private regular file and verifiable ownership")
    return file


def check_digest(actual, expected):
    if not hmac.compare_digest(actual, expected):
        raise ValueError("input differs from the independently approved SHA-256 digest")


def transform(action, archive, destination, key_material, approved):
    if os.name != "posix" or not Path("/dev/fd").is_dir():
        raise ValueError("POSIX descriptor passing is required by this adapter")
    if not re.fullmatch("[0-9a-f]{64}", approved):
        raise ValueError("expected a lower-case SHA-256 digest")
    executable = shutil.which("openssl")
    if not executable:
        raise ValueError("OpenSSL CMS is required")
    directory = private_parent(destination)
    with ExitStack() as stack:
        source = stack.enter_context(private_input(archive))
        key = stack.enter_context(private_input(key_material, single_link=True))
        if not 0 < os.fstat(key.fileno()).st_size <= 65_536:
            raise ValueError("key material exceeds the supported PEM size")
        key_fd = key.fileno()
        cmd = [executable, "cms", "-binary"]
        if action == "protect":
            cert = key.read(65_537)
            check_digest(hashlib.sha256(cert).hexdigest(), approved)
            # Use the exact certificate bytes just checked.
            snapshot = stack.enter_context(tempfile.TemporaryFile(dir=directory))
            snapshot.write(cert)
            snapshot.seek(0)
            key_fd = snapshot.fileno()
            cmd.extend(["-encrypt", "-stream", "-outform", "DER", "-aes-256-gcm",
                        "-recip", f"/dev/fd/{key_fd}", "-keyopt", "rsa_padding_mode:oaep",
                        "-keyopt", "rsa_oaep_md:sha256"])
        else:
            # Authentication of the sender comes from the independent backup digest.
            # Keep the exact checked ciphertext even if the original is replaced.
            snapshot = stack.enter_context(tempfile.TemporaryFile(dir=directory))
            digest = hashlib.sha256()
            while chunk := source.read(1024 * 1024):
                digest.update(chunk)
                snapshot.write(chunk)
            check_digest(digest.hexdigest(), approved)
            snapshot.seek(0)
            source = snapshot
            cmd.extend(["-decrypt", "-inform", "DER", "-inkey", f"/dev/fd/{key_fd}",
                        "-passin", "pass:"])
        staged = stack.enter_context(tempfile.NamedTemporaryFile(dir=directory))
        # Discard backend diagnostics because filenames, keys and archive contents are sensitive.
        result = subprocess.run(cmd, stdin=source, stdout=staged, stderr=subprocess.DEVNULL,
                                pass_fds=(key_fd,), check=False)
        if result.returncode:
            raise ValueError("OpenSSL rejected the operation")
        staged.flush()
        if action == "protect" and os.fstat(staged.fileno()).st_size == 0:
            raise ValueError("OpenSSL produced no CMS archive; use a qualified OpenSSL build")
        os.fsync(staged.fileno())
        staged.seek(0)
        output_digest = hashlib.file_digest(staged, "sha256").hexdigest()
        os.link(staged.name, destination)  # Atomic publication fails if the name already exists.
        dir_fd = os.open(directory, os.O_DIRECTORY)
        try:
            os.fsync(dir_fd)
        finally:
            os.close(dir_fd)
        return output_digest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("protect", "recover"))
    parser.add_argument("--profile", required=True, choices=(PROFILE,))
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--key-material", required=True, type=Path,
                        help="public recipient certificate for protect, separated mounted private key for recover")
    parser.add_argument("--approved-sha256", required=True,
                        help="trusted PEM certificate digest for protect, trusted ciphertext digest for recover")
    args = parser.parse_args()
    try:
        print(transform(args.action, args.input, args.output, args.key_material, args.approved_sha256))
    except (OSError, ValueError) as exc:
        # Pathnames and backend diagnostics are excluded from operational output.
        print(str(exc) if isinstance(exc, ValueError) else "archive file operation failed", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
