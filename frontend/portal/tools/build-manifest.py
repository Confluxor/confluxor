"""Produce deterministic hash and compressed size evidence for each static release input."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

BASE = Path(__file__).resolve().parents[1]


def manifest(root=BASE / "dist"):
    entries = []
    for path in sorted(root.rglob("*")):
        if path.is_file():
            data = path.read_bytes()
            entries.append({"path": path.relative_to(root).as_posix(), "sha256": hashlib.sha256(data).hexdigest(),
                            "bytes": len(data), "gzipBytes": len(gzip.compress(data, mtime=0))})
    if not any(row["path"] == "index.html" for row in entries):
        raise ValueError("Static entry document is missing")
    return {
        "assets": entries,
        "compressedTotalBytes": sum(row["gzipBytes"] for row in entries),
        "assetTotalBytes": sum(row["bytes"] for row in entries),
        "initialCompressedBytes": sum(row["gzipBytes"] for row in entries if row["path"] == "index.html" or row["path"].startswith("assets/index-")),
        "dependencyLockSha256": hashlib.sha256((BASE / "package-lock.json").read_bytes()).hexdigest(),
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check-budget", action="store_true")
    options = parser.parse_args()
    evidence = manifest()
    target = BASE / "evidence/assets.json"
    target.parent.mkdir(exist_ok=True)
    target.write_text(json.dumps(evidence, indent=2) + "\n")
    print(json.dumps(evidence))
    if options.check_budget and (evidence["initialCompressedBytes"] > 105_000 or evidence["compressedTotalBytes"] > 155_000):
        raise SystemExit("Frontend transfer budget exceeded")
