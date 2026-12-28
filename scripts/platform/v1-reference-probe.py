"""Launch the registered standalone probes with disposable inputs."""
from contextlib import contextmanager
import importlib.util
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
import v1_reference_extensions as registration

ENV = {key: value for key, value in os.environ.items()
       if not key.upper().startswith(("PG", "ORCHESTRIX_SECRET_", "CONFLUXOR_SECRET_", "CONFLUXOR_MANAGEMENT_"))}
ENV.update(DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_TELEMETRY_OPTOUT="1")
BUILD = ["--disable-build-servers", "-p:UseSharedCompilation=false", "-p:NuGetAudit=true", "-p:NuGetAuditMode=all"]


def run(command, data=None):
    return subprocess.run(command, cwd=ROOT, env=ENV, input=data, text=True,
                          stdin=subprocess.DEVNULL if data is None else None, timeout=240).returncode


def host(name, scratch, *arguments, data=None):
    artifacts = Path(ENV.pop("CONFLUXOR_CI_NATIVE_ARTIFACTS", scratch / "artifacts"))
    if not artifacts.is_absolute():
        raise ValueError("Expected an absolute native build path")
    return run(["dotnet", "run", "--file", f"{registration.HOST_DIR}/{name}Checks.cs",
                "--no-launch-profile", "--artifacts-path", str(artifacts),
                *BUILD, "--", *map(str, arguments)], data)


def qualification_refresh(scratch):
    # The program prints its own exact summary line after its last check.
    project = f"{registration.V08}/QualificationRefreshChecks/QualificationRefreshChecks.csproj"
    return run(["dotnet", "run", "--project", project, "--no-launch-profile", "--artifacts-path", str(scratch / "artifacts"),
                *BUILD])


def personal_catalogue(scratch):
    project = f"{registration.V08}/PersonalCatalogueWorkerChecks/PersonalCatalogueWorkerChecks.csproj"
    result = subprocess.run(["dotnet", "run", "--project", project, "--no-launch-profile",
                             "--artifacts-path", str(scratch / "artifacts"), *BUILD], cwd=ROOT, env=ENV,
                            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, text=True, timeout=240)
    print(result.stdout, end="")
    if result.returncode == 0:
        count = sum(line.startswith("PASS ") for line in result.stdout.splitlines())
        print(f"Personal catalogue: {count} passed, 0 failed, 0 skipped.")
    return result.returncode


@contextmanager
def scm(scratch):
    git = str(Path(shutil.which("git")).resolve())
    ssl = str(Path(shutil.which("openssl")).resolve())
    with subprocess.Popen([sys.executable, "-I", "-B", str(ROOT / registration.V08 / "remote_scm_fixture.py"),
                           "--cleanup", "--git", git, "--openssl", ssl], cwd=scratch,
                          env={"HOME": str(scratch), "PATH": os.defpath},
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as child:
        try:
            descriptor = scratch / "endpoint-at03.json"
            deadline = time.monotonic() + 20
            while not descriptor.is_file():
                if child.poll() is not None or time.monotonic() >= deadline:
                    raise RuntimeError("Disposable SCM fixture did not start")
                time.sleep(.05)
            yield descriptor, git
        finally:
            if child.poll() is None:
                child.terminate()
                try:
                    child.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait(timeout=5)


def postgres(name, scratch):
    source = ROOT / "tests/independent/persistence/test_t05_postgresql.py"
    spec = importlib.util.spec_from_file_location("reference_postgres", source)
    helper = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helper)

    class ProbeDatabase(helper.DisposablePostgreSqlFixture, unittest.TestCase):
        extra_tools = ("openssl",)
        log_directory = "v02/native-host-" + name

        @classmethod
        def start(cls):
            cls.certificate = cls.root / "server.crt"
            key = cls.root / "server.key"
            result = subprocess.run([cls.tools["openssl"], "req", "-x509", "-newkey", "rsa:2048",
                                     "-nodes", "-keyout", str(key), "-out", str(cls.certificate), "-days", "1",
                                     "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1"],
                                    env=ENV, capture_output=True, timeout=15)
            if result.returncode:
                raise RuntimeError("Disposable PostgreSQL TLS generation failed")
            key.chmod(0o600)
            with (cls.data / "postgresql.conf").open("a") as config:
                config.write("\nssl = on\nssl_cert_file = '../server.crt'\nssl_key_file = '../server.key'\n")
            super().start()

        @classmethod
        def prepare_databases(cls):
            cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")

    try:
        ProbeDatabase.setUpClass()
        args = (ProbeDatabase.port, ProbeDatabase.certificate)
        password = ProbeDatabase.password + "\n"
        if name == "ImportedSourceJourney":
            with scm(scratch) as peer:
                return host(name, scratch, *args, *peer, data=password)
        return host(name, scratch, *args, data=password)
    finally:
        ProbeDatabase.doClassCleanups()
        if ProbeDatabase.tearDown_exceptions:
            raise RuntimeError("Disposable PostgreSQL cleanup could not be confirmed")


def docker(name, scratch):
    config, ownership = scratch / "docker-config", scratch / "ownership"
    for directory in (config, ownership):
        directory.mkdir(mode=0o700)
    command = registration.docker_cli
    engine, os_type = command(config, "info", "--format", "{{.ID}} {{.OSType}}").split()
    if os_type != "linux":
        raise RuntimeError("Requires the local Linux fixture engine")
    if sys.platform == "linux" and "name=rootless" not in command(
            config, "info", "--format", "{{range .SecurityOptions}}{{println .}}{{end}}").splitlines():
        raise RuntimeError("Linux verification requires an existing rootless Docker daemon")
    if command(config, "ps", "-aq", "--filter", "label=org.orchestrix.build.owner"):
        raise RuntimeError("An existing Build container prevents the isolated run")
    args = (str(Path(shutil.which("docker")).resolve()), registration.docker_configuration(), config, ownership, engine)
    if name == "DockerBuildImageVolumes":
        return host(name, scratch, *args, registration.LOCAL_VERIFIER, registration.POSTGRES_IMAGE)
    image = ENV["CONFLUXOR_TEST_CLI_VERIFIER_IMAGE"]
    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    if command(config, "image", "inspect", "--format",
               '{{index .Config.Labels "org.opencontainers.image.revision"}}', image) != revision:
        raise RuntimeError("CLI verifier image does not match the checkout revision")
    return host(name, scratch, *args, image)


def real_git_tree(scratch):
    repo = scratch / "repo"
    base = repo / "tests/independent"
    (base / "registered").mkdir(parents=True)
    (base / "blocked").write_text("fixture regular file\n")
    (base / "registered/test_registered.py").write_text("# fixture\n")
    git_env = {key: value for key, value in ENV.items() if not key.startswith("GIT_")}
    git_env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull)
    git = ["git", "-C", str(repo)]
    subprocess.run([*git, "init", "--quiet", "--template="], env=git_env, check=True)
    subprocess.run([*git, "add", "--", "tests"], env=git_env, check=True)
    tree = subprocess.check_output([*git, "write-tree"], env=git_env, text=True).strip()
    listing = scratch / "git-tree.bin"
    listing.write_bytes(subprocess.check_output([*git, "ls-tree", "-rzt", tree], env=git_env))
    return listing


def main():
    if len(sys.argv) != 2:
        return 2
    name = sys.argv[1]
    if name not in {*registration.HOST, "cli-export-tls", "cli-help", registration.PERSONAL_CATALOGUE, registration.QUALIFICATION_REFRESH}:
        return 2
    os.umask(0o077)
    with tempfile.TemporaryDirectory(prefix="confluxor-reference-probe-",
                                     dir="/private/tmp" if sys.platform == "darwin" else None) as directory:
        scratch = Path(directory).resolve()
        if name == registration.PERSONAL_CATALOGUE:
            return personal_catalogue(scratch)
        if name == registration.QUALIFICATION_REFRESH:
            return qualification_refresh(scratch)
        if name == "cli-export-tls":
            output = scratch / "cli"
            status = run(["dotnet", "publish", "tools/ConfluxorCli/ConfluxorCli.csproj", "-c", "Release",
                          "--no-self-contained", "-p:PublishAot=false", "-m:1", "-o", str(output), *BUILD])
            if status:
                return status
            return run([sys.executable, "-I", "-B", registration.EXPORT_TLS, str(output / "confluxor.dll"), str(scratch)])
        if name == "cli-help":
            output = scratch / "cli"
            status = run(["dotnet", "build", "tools/ConfluxorCli/ConfluxorCli.csproj", "-c", "Release", "-m:1",
                          "-o", str(output), *BUILD])
            if status:
                return status
            result = subprocess.run([sys.executable, "-I", "-B", registration.CLI_HELP], cwd=ROOT, text=True,
                                    env=dict(os.environ, CONFLUXOR_CLI=str(output / "confluxor.dll"), DOTNET_CLI_HOME=str(scratch)),
                                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            print(result.stdout, end="")
            total = re.search(r"^Ran ([1-9][0-9]*) tests in ", result.stdout, re.M)
            if result.returncode or not total or not result.stdout.rstrip().endswith("\nOK"):
                return result.returncode or 1
            print(f"Offline CLI help: {total[1]} passed, 0 failed, 0 skipped.")
            return 0
        if name in registration.HOST_POSTGRES:
            return postgres(name, scratch)
        if name in registration.HOST_DOCKER:
            return docker(name, scratch)
        if name == "ManagementLoopbackHost":
            return host(name, scratch, scratch)
        if name == "RemoteCreationPath":
            return host(name, scratch, real_git_tree(scratch))
        return host(name, scratch)


if __name__ == "__main__":
    sys.exit(main())
