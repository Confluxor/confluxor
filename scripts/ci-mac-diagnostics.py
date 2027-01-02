"""Emit only fixed diagnostic labels. Never persist the input stream or exception text."""
import sys


LABELS = {
    "hardware virtualization": "virtualization-warning",
    "hardware virtualisation": "virtualization-warning",
    "nested virtualization": "nested-virtualization",
    "certificate": "certificate",
    "hostname mismatch": "hostname-mismatch",
    "incomplete": "incomplete",
    "timed out": "timeout",
    "timeout": "timeout",
    "connection refused": "connection-refused",
    "permission denied": "permission-denied",
    "filenotfounderror": "missing-file",
    "assertionerror": "assertion",
    "importedsourcejourney": "imported-source-journey",
    "localcliverifier": "local-cli-verifier",
    "docker": "container-engine",
    "limactl": "lima",
}


def classify(lines):
    observed = set()
    for line in lines:
        lower = line.lower()
        observed.update(label for phrase, label in LABELS.items() if phrase in lower)
    return sorted(observed) or ["no-known-marker"]


if __name__ == "__main__":
    print(*classify(iter(lambda: sys.stdin.buffer.readline(65536).decode("utf-8", "replace"), "")), sep="\n")
