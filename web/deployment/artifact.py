"""Build and inspect deterministic, portable website release envelopes."""

import argparse
import hashlib
import io
import json
import re
import stat
import zipfile
from html.parser import HTMLParser
from urllib.parse import urlsplit
from pathlib import Path

DOMAIN = "confluxor.io"
MODE = "public-prelaunch"
MAX_BYTES = 4_000_000
REVISION = re.compile(r"[0-9a-f]{40}")
DIGEST = re.compile(r"[0-9a-f]{64}")
ROUTES = {"", "architecture", "cli", "configuration", "contributing", "docs", "features",
          "getting-started", "installation", "observability", "portal", "releases", "roadmap", "security"}
PAGES = {f"{r}/index.html" if r else "index.html" for r in ROUTES} | {"404.html"}
REQUIRED = PAGES | {"robots.txt", "sitemap.xml"}
REQUIRED_ASSETS = {"site.js", "countdown.js", "mark.svg", "images/share.png"}
HASHED_ASSET = re.compile(r"assets/([0-9a-f]{64})/(.+)")
CSS = re.compile(r"_astro/[A-Za-z0-9_.-]+\.[A-Za-z0-9_-]+\.css")
ASSET = re.compile(r"(?:(?:diagrams|images)/[A-Za-z0-9_-]+\.(?:svg|png)|(?:mark(?:-[a-z0-9-]+)?\.svg|(?:site|countdown)(?:[.-][a-zA-Z0-9-]+)*\.(?:mjs|js)))")
PRIVATE = re.compile(rb"github\.com[/:]mmeshref/(?:orchestrix|confluxor)|api\.github\.com/repos/mmeshref|ghcr\.io/mmeshref|(?:/Users/|/private/tmp/|/home/|/var/folders/)|-----BEGIN [A-Z ]*PRIVATE KEY|(?:AKIA|ASIA)[A-Z0-9]{16}|github_pat_|gh[pousr]_[A-Za-z0-9]{30,}|private-v1-autonomous|docs/(?:audit|verification|development)/|\.tfstate\b|git clone |brew install (?:orchestrix|confluxor)|docker pull |dotnet run --project", re.I)
TYPES = {".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8",
         ".js": "text/javascript; charset=utf-8", ".mjs": "text/javascript; charset=utf-8",
         ".xml": "application/xml; charset=utf-8", ".txt": "text/plain; charset=utf-8",
         ".png": "image/png", ".svg": "image/svg+xml"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def json_bytes(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":")).encode() + b"\n"


def mutable(path):
    return path in PAGES or path in {"robots.txt", "sitemap.xml"}


def metadata(path):
    content_type = TYPES[Path(path).suffix]
    cache = "public, max-age=0, must-revalidate" if mutable(path) else "public, max-age=31536000, immutable"
    return {"type": content_type, "cache": cache}


class PublicPage(HTMLParser):
    """Independently check static visitor actions and per-page publication metadata."""

    def __init__(self, *, archived=False):
        super().__init__(convert_charrefs=True)
        self.canonical, self.indexing, self.resources = [], [], set()
        self.archived = archived
        self.source_labels = set()
        self.resource = None
        self.label = []

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        if tag == "link" and attrs.get("rel") == "canonical":
            self.canonical.append(attrs.get("href"))
        if tag == "meta" and attrs.get("name") == "robots":
            self.indexing.append(attrs.get("content"))
        if tag == "li" and "data-resource" in attrs:
            require(self.resource is None, "Nested availability state")
            self.resource = attrs["data-resource"]
            self.label = []
        if tag == "a":
            href = attrs.get("href", "")
            url = urlsplit(href)
            local = not url.scheme and not url.netloc and not href.startswith("//")
            require((local or href == "https://github.com/Confluxor/confluxor")
                    and "download" not in attrs and self.resource is None,
                    "Unapproved public resource link")
        if self.resource:
            require(tag not in {"button", "input", "form"}, "Unavailable action is active")

    def handle_data(self, data):
        if self.resource:
            self.label.append(data)

    def handle_endtag(self, tag):
        if tag == "li" and self.resource:
            label = " ".join(" ".join(self.label).split())
            expected = "Coming Soon"
            if self.resource in {"source", "contributing"}:
                # Verified pre-migration archives predate the public repository.
                if not self.archived or not label.endswith("Coming Soon"):
                    expected = "Available"
                self.source_labels.add(expected)
            require(label.endswith(expected), "Incorrect resource availability")
            self.resources.add(self.resource)
            self.resource = None


def manifest(revision, files, *, archived=False):
    require(REVISION.fullmatch(revision), "Full lowercase Git commit required")
    require(REQUIRED <= files.keys(), "Required pre-launch route or asset missing")
    require(len(files) <= 200 and sum(map(len, files.values())) <= MAX_BYTES, "Output size limit exceeded")
    require(files["robots.txt"] == f"User-agent: *\nAllow: /\nSitemap: https://{DOMAIN}/sitemap.xml\n".encode(),
            "Public pre-launch crawler policy required")
    originals = set()
    for path, data in files.items():
        if not mutable(path) and not CSS.fullmatch(path):
            match = HASHED_ASSET.fullmatch(path)
            require(match and ASSET.fullmatch(match[2]) and match[1] == sha(data),
                    f"Unexpected file or incorrect content-addressed asset key: {path}")
            require(match[2] not in originals, "Duplicate logical asset")
            originals.add(match[2])
        require(not PRIVATE.search(data), f"Private content in {path}")
    require(REQUIRED_ASSETS <= originals, "Missing required fingerprinted asset")
    advertised, source_labels = set(), set()
    for path in PAGES:
        page = PublicPage(archived=archived)
        page.feed(files[path].decode("utf-8"))
        page.close()
        expected = [] if path == "404.html" else [f"https://{DOMAIN}/" + path.removesuffix("index.html")]
        require(page.canonical == expected, f"Incorrect canonical URL in {path}")
        require(page.indexing == (["index,follow"] if expected else ["noindex,nofollow,nosnippet,noarchive"]),
                f"Incorrect indexability in {path}")
        advertised.update(page.resources)
        source_labels.update(page.source_labels)
    require(len(source_labels) <= 1, "Inconsistent source availability")
    require({"source", "downloads", "installation", "homebrew", "packages", "containers",
             "contributing", "artifacts", "documentation", "screenshots"} <= advertised,
            "Missing resource availability")
    require(b"public pre-launch" in files["index.html"].lower(), "Expected public pre-launch build")
    return {"schema": 1, "revision": revision, "mode": MODE, "origin": f"https://{DOMAIN}",
            "files": {key: {"sha256": sha(data), "bytes": len(data), **metadata(key)}
                      for key, data in sorted(files.items())}}


def pack(root, revision):
    require(root.is_dir() and not root.is_symlink(), "Expected regular build directory")
    files = {}
    for file in sorted(root.rglob("*")):
        require(not file.is_symlink(), "Symlink in built output")
        if file.is_dir():
            continue
        require(file.is_file() and file.stat().st_size <= MAX_BYTES, "Invalid built file")
        key = file.relative_to(root).as_posix()
        if key == ".nojekyll":
            require(file.stat().st_size == 0, "Unexpected .nojekyll contents")
            continue
        files[key] = file.read_bytes()
    document = manifest(revision, files)
    out = io.BytesIO()
    with zipfile.ZipFile(out, "w") as archive:
        for key, data in [("manifest.json", json_bytes(document)), *[("site/" + k, v) for k, v in sorted(files.items())]]:
            member = zipfile.ZipInfo(key, (1980, 1, 1, 0, 0, 0))
            member.create_system = 3
            member.external_attr = (stat.S_IFREG | 0o444) << 16
            archive.writestr(member, data)
    return out.getvalue()


def inspect(payload, digest, revision=None, *, archived=False):
    require(DIGEST.fullmatch(digest) and sha(payload) == digest, "Archive SHA-256 mismatch")
    require(len(payload) <= MAX_BYTES + 200_000, "Oversized archive")
    with zipfile.ZipFile(io.BytesIO(payload)) as archive:
        members = archive.infolist()
        names = [i.filename for i in members]
        require(0 < len(names) <= 201 and len(set(names)) == len(names), "Invalid archive directory")
        require("manifest.json" in names, "Missing manifest")
        require(all(i.compress_type == zipfile.ZIP_STORED and stat.S_ISREG(i.external_attr >> 16)
                    and (i.filename.startswith("site/") or i.filename == "manifest.json")
                    and i.file_size <= MAX_BYTES for i in members), "Unexpected archive member")
        files = {name[5:]: archive.read(name) for name in names if name.startswith("site/")}
        doc = json.loads(archive.read("manifest.json"))
        require(revision is None or doc["revision"] == revision, "Wrong publication revision")
        require(doc == manifest(doc["revision"], files, archived=archived), "Invalid manifest or file checksum")
    return doc, files


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("dist", type=Path)
    parser.add_argument("revision")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    data = pack(args.dist, args.revision)
    digest = sha(data)
    doc, _ = inspect(data, digest, args.revision)
    args.output.mkdir(parents=True, exist_ok=True)
    for name, contents in {"site.zip": data, "manifest.json": json_bytes(doc),
                           "SHA256SUMS": f"{digest}  site.zip\n".encode()}.items():
        (args.output / name).write_bytes(contents)
    print(f"{digest}  site.zip")


if __name__ == "__main__":
    main()
