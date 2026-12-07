"""Native Windows acceptance of the installed Kestrel listener and queue, using only synthetic input."""
import argparse
import contextlib
import ctypes
from ctypes import wintypes
import hashlib
import http.client
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import ssl
import stat
import subprocess
import sys
import tempfile
import time
import uuid


def native_architecture():
    process, machine = wintypes.USHORT(), wintypes.USHORT()
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.GetCurrentProcess.restype = wintypes.HANDLE
    check = kernel.IsWow64Process2
    check.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.USHORT), ctypes.POINTER(wintypes.USHORT)]
    check.restype = wintypes.BOOL
    if not check(kernel.GetCurrentProcess(), ctypes.byref(process), ctypes.byref(machine)):
        raise RuntimeError("Native Windows architecture detection failed")
    if process.value:
        raise RuntimeError("This fixture requires a native Python runtime")
    return {0x8664: "x64", 0xAA64: "arm64"}.get(machine.value, "unsupported")


def require(check, detail):
    if not check:
        raise RuntimeError(detail)


def establish_private_acl(directory, env):
    pwsh = shutil.which("pwsh.exe")
    require(pwsh, "PowerShell 7 is required to set the private NTFS fixture ACL")
    # Python may use OWNER RIGHTS for a private temporary directory. Give the
    # verified owner an explicit ACE before creating any grants or queue files.
    command = r"""
    $ErrorActionPreference = 'Stop'
    $directory = [IO.DirectoryInfo]::new($env:ORCHESTRIX_FIXTURE_DIRECTORY)
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $sid = [Security.Principal.SecurityIdentifier]
    $trusted = @($user, $sid::new('S-1-5-18'), $sid::new('S-1-5-32-544'))
    $inheritance = [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
    $original = [IO.FileSystemAclExtensions]::GetAccessControl($directory)
    if (($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $original.GetOwner($sid) -ne $user) {
        throw 'Expected an owned, unlinked fixture directory.'
    }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($principal in $trusted) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $principal, 'FullControl', $inheritance, 'None', 'Allow'))
    }
    [IO.FileSystemAclExtensions]::SetAccessControl($directory, $acl)
    $actual = [IO.FileSystemAclExtensions]::GetAccessControl($directory)
    $rules = $actual.GetAccessRules($true, $true, $sid)
    if (!$actual.AreAccessRulesProtected -or $actual.GetOwner($sid) -ne $user -or
        $rules.Count -ne $trusted.Count -or
        @($rules.IdentityReference.Value | Sort-Object -Unique).Count -ne $trusted.Count -or
        @($rules | Where-Object {
            $_.IdentityReference -notin $trusted -or $_.AccessControlType -ne 'Allow' -or
            $_.FileSystemRights -ne 'FullControl' -or $_.InheritanceFlags -ne $inheritance -or
            $_.PropagationFlags -ne 'None' -or $_.IsInherited
        }).Count) {
        throw 'Expected an explicit private fixture ACL.'
    }
    """
    result = subprocess.run([pwsh, "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command],
                            env={**env, "ORCHESTRIX_FIXTURE_DIRECTORY": directory}, timeout=15,
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    require(result.returncode == 0, "Could not establish the private NTFS fixture ACL")


def run(args):
    require(sys.platform == "win32", "A designated native Windows test host is required")
    require(native_architecture() == args.arch, "Unexpected Windows architecture")
    require(args.parent.is_absolute(), "An absolute designated state parent is required")
    for item in (args.parent, *args.parent.parents):
        require(not item.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT, "Linked test directory")
    worker, parent, anchor = args.worker.resolve(strict=True), args.parent.resolve(strict=True), args.ca.resolve(strict=True)
    dotnet = shutil.which("dotnet")
    require(dotnet and worker.is_file() and parent.is_dir() and anchor.is_file(), "Incomplete fixture prerequisites")
    require(len(args.pin) == 64 and all(c in "0123456789abcdefABCDEF" for c in args.pin), "Invalid fixture leaf pin")
    env = {k: v for k, v in os.environ.items() if k.upper() in {
        "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA",
        "PATH", "PATHEXT", "PROGRAMFILES", "PROGRAMFILES(X86)", "SYSTEMDRIVE", "DOTNET_ROOT"}}
    env.update(DOTNET_CLI_UI_LANGUAGE="en", DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
               DOTNET_CLI_TELEMETRY_OPTOUT="1")
    info = subprocess.check_output([dotnet, "--info"], env=env, text=True, timeout=15)
    require(any(line.split() == ["RID:", "win-" + args.arch] for line in info.splitlines()), "Unexpected SDK RID")
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    ctx.load_verify_locations(cafile=str(anchor))
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2
    with tempfile.TemporaryDirectory(dir=parent, prefix="v06-listener-") as state:
        establish_private_acl(state, env)

        def free_port():
            with socket.socket() as probe:
                probe.bind(("127.0.0.1", 0))
                return probe.getsockname()[1]
        port = free_port()
        read, submit = secrets.token_hex(32), secrets.token_hex(32)
        grant_file = Path(state) / "management.frames"
        grant_file.write_bytes((read + "\n" + submit + "\n").encode("ascii"))
        public = dict(PORT=str(port), WINDOWS_CERT_SHA256=args.pin, STATE_DIR=state, PORTAL="disabled",
                      CREDENTIAL_BACKEND="windows-file", WINDOWS_GRANT_FILE=str(grant_file), ADMISSION="enabled", DISPATCH="disabled", PUBLICATION="disabled")
        baseline = {**env, **{"ORCHESTRIX_MANAGEMENT_" + key: val for key, val in public.items()}}

        @contextlib.contextmanager
        def launch(settings):
            proc = subprocess.Popen([dotnet, str(worker), "manage"], env=settings, stdin=subprocess.DEVNULL,
                                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            try:
                yield proc
            finally:
                if proc.poll() is None:
                    proc.kill()
                proc.wait(timeout=15)

        def request(path, method="GET", token=None):
            with contextlib.closing(http.client.HTTPSConnection("127.0.0.1", port, timeout=2, context=ctx)) as conn:
                conn.connect()
                require(hashlib.sha256(conn.sock.getpeercert(binary_form=True)).hexdigest() == args.pin.lower(),
                        "Handshake succeeded with an unexpected leaf")
                conn.request(method, path, headers={} if token is None else {"Authorization": "Bearer " + token})
                response = conn.getresponse()
                return response.status, response.read(4096)

        def ready(proc):
            deadline = time.monotonic() + 25
            while time.monotonic() < deadline:
                require(proc.poll() is None, "Worker exited before readiness")
                try:
                    if request("/health/ready")[0] == 200:
                        return
                except (ConnectionRefusedError, ConnectionResetError, TimeoutError):
                    pass
                time.sleep(0.1)
            raise RuntimeError("TLS readiness deadline expired")

        job = str(uuid.uuid4())
        path = "/api/v1/tasks/" + job
        pins = [args.pin, args.expired, args.wrong_san, args.client_only, args.key_denied]
        require(all(len(v) == 64 and all(c in "0123456789abcdefABCDEF" for c in v) for v in pins)
                and len({v.upper() for v in pins}) == len(pins), "Distinct SHA-256 fixture pins are required")
        # Store lookup only. Emit no subject, account or key information.
        ps = shutil.which("powershell.exe")
        require(ps, "Windows PowerShell is required to check designated public certificates")
        check_pins = r"""
        $ErrorActionPreference = 'Stop'
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
          $stored = @(Get-ChildItem Cert:\LocalMachine\My | ForEach-Object {
            [BitConverter]::ToString($sha.ComputeHash($_.RawData)).Replace('-', '')
          })
          foreach ($pin in $env:FIXTURE_PINS.Split(',')) {
            if (@($stored | Where-Object { $_ -eq $pin }).Count -ne 1) { exit 1 }
          }
        } finally { $sha.Dispose() }
        """
        checked = subprocess.run([ps, "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", check_pins],
                                 env={**env, "FIXTURE_PINS": ",".join(pins)}, timeout=15,
                                 stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        require(checked.returncode == 0, "Designated leaf material missing or ambiguous in LocalMachine/My")
        for change in [
            {"ORCHESTRIX_MANAGEMENT_WINDOWS_CERT_SHA256": "non-hex"},
            {"ORCHESTRIX_MANAGEMENT_WINDOWS_CERT_SHA256": secrets.token_hex(32)},
            {"ORCHESTRIX_MANAGEMENT_CERT_PEM": str(anchor)},
            *({"ORCHESTRIX_MANAGEMENT_WINDOWS_CERT_SHA256": v} for v in pins[1:])
        ]:
            with launch({**baseline, **change}) as denied:
                require(denied.wait(timeout=20) == 1, "Invalid certificate selection accepted")
                require(not (Path(state) / "management.lock").exists(), "Rejected listener reached queue ownership")
        with launch({**baseline, "ORCHESTRIX_MANAGEMENT_WINDOWS_GRANT_FILE": str(grant_file.with_name("missing"))}) as denied:
            require(denied.wait(timeout=15) == 1, "Missing grant file accepted")
            require(not (Path(state) / "management.lock").exists(), "Missing grants reached queue ownership")
        with launch(baseline) as proc:
            ready(proc)
            require(request(path)[0] == 401 and request(path, "PUT", read)[0] == 403,
                    "Runtime authorization was not enforced")
            require(request(path, "PUT", submit)[0] == 202, "Synthetic submission was not admitted")
            require(request(path, "PUT", submit)[0] == 200, "Idempotent submission did not replay")
            with launch({**baseline, "ORCHESTRIX_MANAGEMENT_PORT": str(free_port())}) as competitor:
                require(competitor.wait(timeout=15) == 1, "Duplicate management owner accepted")
        # launch() forcibly terminated the exact process after the durable acknowledgement.
        with launch(baseline) as restarted:
            ready(restarted)
            code, body = request(path, token=read)
            result = json.loads(body)
            require(code == 200 and result.get("id") == job and result.get("state") == "queued",
                    "Durable task disappeared at restart")
    with worker.open("rb") as artifact:
        digest = hashlib.file_digest(artifact, "sha256").hexdigest()
    print(json.dumps({"native": "win-" + args.arch, "workerSha256": digest,
                      "passed": 1, "failed": 0, "skipped": 0}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--arch", required=True, choices=("x64", "arm64"))
    parser.add_argument("--worker", required=True, type=Path)
    parser.add_argument("--parent", required=True, type=Path)
    parser.add_argument("--ca", required=True, type=Path)
    parser.add_argument("--pin", required=True)
    for case in ("expired", "wrong-san", "client-only", "key-denied"):
        parser.add_argument("--" + case, required=True)
    try:
        run(parser.parse_args())
    except Exception as error:
        # Deliberately exclude subprocess input, request headers and raw service diagnostics.
        print("Native listener verification failed:", str(error) if isinstance(error, RuntimeError) else type(error).__name__,
              file=sys.stderr)
        sys.exit(1)
