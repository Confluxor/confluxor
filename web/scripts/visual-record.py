"""Bind owner-reviewed native reference images to the source and the two rendered sites."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import platform
import re
import struct
import subprocess
import sys

WEB = Path(__file__).resolve().parents[1]
ROOT = WEB / "tests/visual/refined-hybrid-v1-portal"
IMAGES = ROOT / "darwin-arm64"
RECORD = ROOT / "proposal.json"
APPROVAL = ROOT / "owner-approved.sha256"
STATES = ("private-preview", "public-prelaunch")


def digest(data):
    return sha256(data).hexdigest()


def git(*args):
    return subprocess.check_output(["git", *args], cwd=WEB.parent)


def names():
    spec = (WEB / "tests/visual/site.spec.ts").read_text()
    cases = re.findall(r'^  \["([a-z-]+)", "[^"]+", (\d+), (\d+), "(?:dark|light)"\],$', spec, re.M)
    if len(cases) != 11 or len({case[0] for case in cases}) != 11:
        raise ValueError("Unexpected native visual scenario inventory")
    return {f"{state}-{name}.png": (int(w), int(h)) for state in STATES for name, w, h in cases}


def tree_digest(path):
    if not (path / "index.html").is_file():
        raise ValueError(f"Missing rendered site in {path}")
    objects = {str(f.relative_to(path)): digest(f.read_bytes()) for f in sorted(path.rglob("*")) if f.is_file()}
    return digest(json.dumps(objects, sort_keys=True).encode())


def evidence():
    if platform.system() != "Darwin" or platform.machine() != "arm64":
        raise ValueError("Native reference requires Darwin arm64")
    expected = names()
    if {p.name for p in IMAGES.glob("*.png")} != expected.keys():
        raise ValueError("The complete set of 22 proposed native images is required")
    hashes = {}
    for name, (width, min_height) in expected.items():
        image = (IMAGES / name).read_bytes()
        if image[:16] != b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR" or len(image) < 45:
            raise ValueError(f"Invalid PNG {name}")
        w, h = struct.unpack(">II", image[16:24])
        if w != width or h < min_height:
            raise ValueError(f"Wrong native viewport for {name}")
        hashes[name] = digest(image)
    stats = json.loads((WEB / ".reports/prelaunch/playwright.json").read_text())["stats"]
    if [stats[k] for k in ("expected", "unexpected", "skipped", "flaky")] != [135, 0, 0, 0]:
        raise ValueError("All 135 browser cases must pass")
    # A later commit can add the exact reviewed images and approval without changing source.
    paths = git("ls-tree", "-r", "-z", "HEAD", "--", "web", ".github/workflows")
    source = [line for line in paths.split(b"\0") if line and
              b"\tweb/tests/visual/refined-hybrid-v1-portal/" not in line]
    return {"source": digest(b"\0".join(source)), "images": hashes,
            "privatePreview": tree_digest(WEB / "dist"),
            "publicPrelaunch": tree_digest(WEB / ".reports/prelaunch/public-dist"),
            "visualClock": "2026-12-09T12:00:00Z"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=["prepare", "record", "approve", "verify"])
    parser.add_argument("--sha256", help="Digest explicitly approved by the owner")
    args = parser.parse_args()
    if args.operation == "prepare":
        if git("status", "--porcelain").strip() or RECORD.exists() or list(IMAGES.glob("*.png")):
            raise ValueError("Capture into a clean exact candidate with an empty Refined Hybrid proposal directory")
        return
    current = evidence()
    if args.operation == "record":
        if git("diff", "HEAD", "--", ".", ":(exclude)web/tests/visual/refined-hybrid-v1-portal").strip():
            raise ValueError("Source changed during capture")
        with RECORD.open("x") as stream:
            json.dump({"revision": git("rev-parse", "HEAD").decode().strip(), **current}, stream, indent=2)
            stream.write("\n")
        print(f"Proposal SHA-256 {digest(RECORD.read_bytes())}. Review all 22 PNGs.")
        return
    recorded = json.loads(RECORD.read_text())
    if not re.fullmatch(r"[0-9a-f]{40}", recorded.pop("revision")) or recorded != current:
        raise ValueError("Proposed source, builds or screenshots differ from this checkout")
    expected = digest(RECORD.read_bytes())
    if args.operation == "approve":
        if args.sha256 != expected:
            raise ValueError("Supply the exact proposal SHA-256 from the owner's visual approval")
        with APPROVAL.open("x") as out:
            out.write(expected + "\n")
    elif APPROVAL.read_text().strip() != expected:
        raise ValueError("The owner approval must identify this exact visual proposal")


if __name__ == "__main__":
    try:
        main()
    except (KeyError, OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
