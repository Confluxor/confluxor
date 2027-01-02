import copy
import io
import shutil
import tempfile
import unittest
import zipfile
from pathlib import Path

import artifact
import maintain
import publish
import smoke


def fixture(root, label="A"):
    files = {name: b"sample" for name in artifact.REQUIRED}
    for name in artifact.REQUIRED_ASSETS:
        body = ("asset " + name).encode()
        files["assets/" + artifact.sha(body) + "/" + name] = body
    files["robots.txt"] = b"User-agent: *\nAllow: /\nSitemap: https://confluxor.io/sitemap.xml\n"
    for name in artifact.PAGES:
        if name == "404.html":
            head = '<meta name="robots" content="noindex,nofollow,nosnippet,noarchive">'
        else:
            href = 'https://confluxor.io/' + name.removesuffix("index.html")
            head = f'<meta name="robots" content="index,follow"><link rel="canonical" href="{href}">'
        states = {"source": "Available", "contributing": "Available"}
        resources = "".join(f'<li data-resource="{key}">{key} <strong>{states.get(key, "Coming Soon")}</strong></li>'
                            for key in ("source", "downloads", "installation", "homebrew", "packages", "containers",
                                        "contributing", "artifacts", "documentation", "screenshots"))
        files[name] = f'<html><head>{head}</head><body>Public pre-launch {label}<a href="https://github.com/Confluxor/confluxor">Source</a><ul>{resources}</ul></body></html>'.encode()
    for name, data in files.items():
        target = root / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
    return files


class MemoryStore:
    def __init__(self):
        self.state = {"current": None, "previous": None}
        self.archives, self.objects, self.records = {}, {}, {}
        self.etag = None
        self.syncs = 0

    def journal(self):
        return copy.deepcopy(self.state), self.etag

    def save_journal(self, state, etag):
        if self.etag != etag:
            raise ValueError("Conflicting publication")
        self.state = copy.deepcopy(state)
        self.etag = (self.etag or 0) + 1
        return self.etag

    def save_artifact(self, key, data):
        self.archives.setdefault(key, data)
        assert self.archives[key] == data

    def load_artifact(self, key):
        return self.archives[key]

    def record(self, key, data):
        self.records[key] = copy.deepcopy(data)

    def sync(self, files, displaced, *, purge=False):
        self.objects.update(files)
        self.syncs += 1
        for key in displaced.keys() - files.keys():
            if purge or artifact.mutable(key):
                self.objects.pop(key, None)


class DeliveryTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.revision = "2" * 40
        self.files = fixture(self.root)
        self.first = artifact.pack(self.root, self.revision)
        self.digest = artifact.sha(self.first)
        self.store = MemoryStore()

    def push(self, envelope=None, check=lambda doc: None):
        data = envelope or self.first
        return publish.transition(self.store, "publish", self.revision, artifact.sha(data), check, data)

    def test_dispatch_approval_is_bound_to_actor_revision_target_and_fresh_run(self):
        env = {"GITHUB_ACTIONS": "true", "GITHUB_EVENT_NAME": "workflow_dispatch", "GITHUB_RUN_ATTEMPT": "1",
               "GITHUB_REPOSITORY": "Confluxor/confluxor", "GITHUB_REPOSITORY_ID": "1481393647",
               "GITHUB_REPOSITORY_OWNER_ID": "373548068", "GITHUB_REF": "refs/heads/main",
               "GITHUB_TRIGGERING_ACTOR": "mmeshref", "GITHUB_ACTOR": "mmeshref", "GITHUB_ACTOR_ID": "635129"}
        event = {"inputs": {"operation": "publish", "revision": self.revision, "digest": self.digest,
                            "approval": f"approve publish confluxor.io {self.revision} {self.digest}"}}
        publish.authorize_dispatch(env, event, "publish", self.revision, self.digest)
        for name, value in [("GITHUB_RUN_ATTEMPT", "2"), ("GITHUB_EVENT_NAME", "pull_request"),
                            ("GITHUB_TRIGGERING_ACTOR", "collaborator"), ("GITHUB_REPOSITORY_OWNER_ID", "99"),
                            ("GITHUB_REPOSITORY", "mmeshref/confluxor"), ("GITHUB_REPOSITORY_ID", "99"),
                            ("GITHUB_REF", "refs/heads/dev"), ("GITHUB_REPOSITORY_OWNER_ID", "635129"),
                            ("GITHUB_ACTOR_ID", "373548068"), ("GITHUB_ACTOR", "Confluxor"),
                            ("GITHUB_REPOSITORY", "mmeshref/orchestrix"), ("GITHUB_REPOSITORY", "elsewhere/confluxor")]:
            with self.subTest(name=name), self.assertRaises(ValueError):
                publish.authorize_dispatch({**env, name: value}, event, "publish", self.revision, self.digest)
        for action, rev, digest in [("rollback", self.revision, self.digest), ("publish", "a" * 40, self.digest),
                                     ("publish", self.revision, "b" * 64)]:
            with self.assertRaises(ValueError):
                publish.authorize_dispatch(env, event, action, rev, digest)

        repo = {"private": False, "id": 1481393647, "full_name": "Confluxor/confluxor",
                "owner": {"type": "Organization", "login": "Confluxor", "id": 373548068},
                "permissions": {"admin": True}}
        actor = {"id": 635129, "login": "mmeshref"}
        maintain.check_identity(repo, actor)
        for change in [{"private": True}, {"id": 1}, {"permissions": {"admin": False}},
                       {"owner": {**repo["owner"], "id": actor["id"]}}]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                maintain.check_identity({**repo, **change}, actor)
        with self.assertRaises(ValueError):
            maintain.check_identity(repo, {**actor, "id": repo["owner"]["id"]})

    def test_identical_bytes_independent_of_mtime_and_directory(self):
        with tempfile.TemporaryDirectory() as work:
            shutil.copytree(self.root, Path(work) / "dist", copy_function=shutil.copyfile)
            self.assertEqual(self.first, artifact.pack(Path(work) / "dist", self.revision))
        doc, files = artifact.inspect(self.first, self.digest, self.revision)
        self.assertEqual(files, self.files)
        self.assertEqual(doc["files"]["index.html"]["sha256"], artifact.sha(files["index.html"]))

    def test_forbidden_source_private_code_and_symlinks(self):
        for path, data in [(".env", b"a"), ("docs/internal.md", b"x"), ("state.tfstate", b"{}"),
                           ("diagrams/key.svg", b"https://github.com/mmeshref/confluxor"),
                           ("diagrams/old.svg", b"https://github.com/mmeshref/orchestrix")]:
            target = self.root / path
            target.parent.mkdir(exist_ok=True)
            target.write_bytes(data)
            with self.subTest(path=path), self.assertRaises(ValueError):
                artifact.pack(self.root, self.revision)
            target.unlink()
        (self.root / "diagrams/link.svg").symlink_to(self.root / "index.html")
        with self.assertRaises(ValueError):
            artifact.pack(self.root, self.revision)

    def test_fingerprint_binds_asset_bytes_and_name(self):
        key = next(item for item in self.files if item.endswith("/countdown.js"))
        target = self.root / key
        target.write_bytes(b"another version")
        with self.assertRaises(ValueError):
            artifact.pack(self.root, self.revision)
        fresh = self.root / "assets" / artifact.sha(b"another version") / "countdown.js"
        fresh.parent.mkdir()
        target.rename(fresh)
        doc, _ = artifact.inspect(data := artifact.pack(self.root, self.revision), artifact.sha(data))
        self.assertIn(fresh.relative_to(self.root).as_posix(), doc["files"])

    def test_preview_or_available_product_cannot_be_sealed(self):
        (self.root / "robots.txt").write_text("User-agent: *\nDisallow: /\n")
        with self.assertRaises(ValueError):
            artifact.pack(self.root, self.revision)
        fixture(self.root)
        (self.root / "releases/index.html").write_text("Download Orchestrix V1 now")
        with self.assertRaises(ValueError):
            artifact.pack(self.root, self.revision)

    def test_exact_approval_and_manifest_binding(self):
        with self.assertRaises(ValueError):
            artifact.inspect(self.first, "0" * 64)
        with self.assertRaises(ValueError):
            artifact.inspect(self.first, self.digest, "a" * 40)
        tampered = io.BytesIO()
        with zipfile.ZipFile(io.BytesIO(self.first)) as src, zipfile.ZipFile(tampered, "w") as dest:
            for info in src.infolist():
                body = src.read(info)
                dest.writestr(info, body + b"changed" if info.filename.endswith("/site.js") else body)
        with self.assertRaises(ValueError):
            artifact.inspect(tampered.getvalue(), artifact.sha(tampered.getvalue()))

        stages = ("typecheck", "lint", "format:check", "lock", "unit", "deployment-contracts",
                  "visual-receipts", "audit", "registry-signatures", "build", "output:check",
                  "test:publication", "browser-preflight", "playwright")
        report = {"os": "darwin-arm64", "private": "local-only",
                  "stages": [{"name": name, "status": "passed", "exit": 0, "log": "local-only"} for name in stages],
                  "browserTests": {"passed": 135, "failed": 0, "blocked": 0, "skipped": 0, "details": "local-only"}}
        summary = maintain.public_summary(report)
        self.assertNotIn(b"local-only", artifact.json_bytes(summary))
        self.assertEqual([stage["name"] for stage in summary["stages"]], list(stages))
        for change in [{"os": "linux-x64"}, {"stages": report["stages"][:-1]},
                       {"browserTests": {**report["browserTests"], "blocked": 1}}]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                maintain.public_summary({**report, **change})

    def test_asset_retention_metadata_and_conditional_put(self):
        operations = []
        api = publish.AWS("site-example", "archive-example", "DISTRIBUTIONID")
        api.put = lambda *args, **kwargs: operations.append((args, kwargs))
        calls = []
        def cli(*args):
            calls.append(args)
            return {"Invalidation": {"Id": "example"}}
        api.cli = cli
        api.sync({"index.html": b"v", "images/new.svg": b"n"}, {"images/old.svg": b"o", "404.html": b"4"})
        self.assertEqual([row[0][1] for row in operations], ["images/new.svg", "index.html"])
        self.assertIn("--if-none-match", operations[0][1]["options"])
        self.assertNotIn("--if-none-match", operations[1][1]["options"])
        self.assertIn("404.html", calls[0])
        self.assertNotIn("images/old.svg", str(calls))
        self.assertIn("invalidation-completed", calls[-1])

    def test_failed_initial_smoke_withdraws_candidate(self):
        def check(doc):
            if doc:
                raise ValueError("validation failed")
        with self.assertRaises(ValueError):
            self.push(check=check)
        self.assertEqual({}, self.store.objects)
        self.assertIsNone(self.store.state["current"])
        self.assertEqual(self.store.syncs, 2)

    def test_failed_deployment_automatically_restores_known_good(self):
        self.push()
        fixture(self.root, "B")
        second = artifact.pack(self.root, self.revision)
        def check(doc):
            if self.store.objects["index.html"] != self.files["index.html"]:
                raise ValueError("smoke failed")
        with self.assertRaises(ValueError):
            self.push(second, check)
        self.assertEqual(self.store.objects, self.files)
        self.assertEqual(self.store.state, {"current": self.digest, "previous": None})

    def test_explicit_rollback_only_previous_verified_bytes(self):
        self.push()
        fixture(self.root, "B")
        self.push(artifact.pack(self.root, self.revision))
        with self.assertRaises(ValueError):
            publish.transition(self.store, "rollback", self.revision, "8" * 64, lambda doc: None)
        publish.transition(self.store, "rollback", self.revision, self.digest, lambda doc: None)
        self.assertEqual(self.store.objects, self.files)
        self.assertEqual(self.store.state["current"], self.digest)

        # A pre-migration deployment remains recoverable but cannot be submitted as a new candidate.
        legacy = {key: value.replace(b"Available", b"Coming Soon") for key, value in self.files.items()}
        doc = artifact.manifest(self.revision, legacy, archived=True)
        old = io.BytesIO()
        with zipfile.ZipFile(io.BytesIO(self.first)) as source, zipfile.ZipFile(old, "w") as dest:
            for info in source.infolist():
                data = artifact.json_bytes(doc) if info.filename == "manifest.json" else legacy[info.filename[5:]]
                dest.writestr(info, data)
        digest = artifact.sha(old.getvalue())
        with self.assertRaisesRegex(ValueError, "Incorrect resource availability"):
            self.push(old.getvalue())
        self.store.archives[digest] = old.getvalue()
        self.store.state["current"] = digest
        self.store.objects = legacy.copy()
        self.push()
        publish.transition(self.store, "rollback", self.revision, digest, lambda doc: None)
        self.assertEqual(self.store.objects, legacy)
        self.assertEqual(self.store.state["current"], digest)

    def test_interrupted_process_requires_exact_recovery(self):
        with self.assertRaises(KeyboardInterrupt):
            self.push(check=lambda doc: (_ for _ in ()).throw(KeyboardInterrupt()))
        with self.assertRaises(ValueError):
            self.push()
        with self.assertRaises(ValueError):
            publish.transition(self.store, "recover", self.revision, "0" * 64, lambda doc: None)
        publish.transition(self.store, "recover", self.revision, self.digest, lambda doc: None)
        self.assertEqual({}, self.store.objects)
        self.assertNotIn("pending", self.store.state)

    def test_https_smoke_covers_every_byte_both_names_and_failure_responses(self):
        doc, files = artifact.inspect(self.first, self.digest)
        routes = {"/" + p.removesuffix("index.html") if p.endswith("index.html") else "/" + p: p for p in files}
        headers = {k.lower(): v for k, v in (line.split(": ", 1) for line in
                   (Path(__file__).resolve().parents[1] / "hosting/headers.example").read_text().splitlines())}
        calls, certs = [], []
        from urllib.parse import urlsplit
        def fetch(url):
            calls.append(url)
            u = urlsplit(url)
            if u.hostname == "test.s3.eu-west-2.amazonaws.com":
                return 403, {}, b""
            if u.scheme == "http" or u.hostname.startswith("www."):
                return 308, {"location": "https://confluxor.io" + u.path + "?" + u.query}, b""
            if u.path not in routes:
                return 404, {**headers, "strict-transport-security": "max-age=31536000"}, files["404.html"]
            path = routes[u.path]
            return 200, {**headers, "content-type": artifact.metadata(path)["type"],
                         "cache-control": artifact.metadata(path)["cache"],
                         "strict-transport-security": "max-age=31536000"}, files[path]
        smoke.verify(doc, "test.s3.eu-west-2.amazonaws.com", fetch=fetch, check_cert=certs.append)
        self.assertEqual(certs, ["confluxor.io", "www.confluxor.io"])
        self.assertGreater(len(calls), len(files))
        def broken(url):
            status, h, data = fetch(url)
            if url == "https://confluxor.io/":
                h["content-security-policy"] = "default-src *"
            return status, h, data
        with self.assertRaisesRegex(ValueError, "Content-Security-Policy"):
            smoke.verify(doc, "test.s3.eu-west-2.amazonaws.com", fetch=broken, check_cert=lambda h: None)

    def test_prelaunch_disallows_live_distribution_links(self):
        install = self.root / "installation/index.html"
        install.write_bytes(install.read_bytes().replace(b"Coming Soon", b'<a href="/download/">Coming Soon</a>', 1))
        with self.assertRaisesRegex(ValueError, "Unapproved public resource link"):
            artifact.pack(self.root, self.revision)

    def test_workflows_are_inert_pinned_and_scoped(self):
        workflows = Path(__file__).resolve().parents[2] / ".github/workflows"
        for name in ["website-publish", "website-qualify"]:
            template = workflows / (name + ".yml.disabled")
            active = workflows / (name + ".yml")
            text = (template if template.exists() else active).read_text()
            if active.exists() and template.exists():
                self.assertEqual(active.read_text(), text)
            self.assertEqual(text.count("workflow_dispatch:"), 1)
            for trigger in ["\n  push:", "\n  pull_request", "\n  schedule:", "\n  workflow_run"]:
                self.assertNotIn(trigger, text)
            for line in text.splitlines():
                if "uses:" in line:
                    self.assertRegex(line, r"@[a-f0-9]{40}$")
            self.assertNotIn("contents: write", text)
        publish_workflow = next(workflows.glob("website-publish.yml*")).read_text()
        qualify_workflow = next(workflows.glob("website-qualify.yml*")).read_text()
        delivery = (workflows / "website-delivery.yml").read_text()
        self.assertRegex(maintain.DELIVERY_SHA, r"^[a-f0-9]{40}$")
        self.assertIn(f"uses: Confluxor/confluxor/.github/workflows/website-delivery.yml@{maintain.DELIVERY_SHA}",
                      publish_workflow)
        for workflow in (delivery, qualify_workflow):
            for condition in ("github.repository == 'Confluxor/confluxor'", "github.repository_id == '1481393647'",
                              "github.repository_owner_id == '373548068'", "github.actor_id == '635129'",
                              "github.actor == 'mmeshref'", "github.triggering_actor == github.actor",
                              "github.run_attempt == '1'", "github.ref == 'refs/heads/main'"):
                self.assertIn(condition, workflow)
        self.assertNotIn("id-token: write", qualify_workflow)
        self.assertNotIn("ref: ${{ inputs.revision }}", delivery)
        self.assertRegex(delivery, r"ref: [a-f0-9]{40}")
        self.assertIn("persist-credentials: false", delivery)
        self.assertIn("inputs.operation == 'verify' && vars.WEBSITE_PUBLICATION_ENABLED == 'false'", delivery)


if __name__ == "__main__":
    unittest.main()
