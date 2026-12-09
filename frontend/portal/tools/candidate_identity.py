"""Identity checks shared by the integrated profile and disposable Worker journeys."""
from pathlib import Path
import re
import subprocess

DELIVERIES = (
    "2e9cc28f9087017b27dd37c8bc963bb6c141721f",
    "bb3f4f8ba80e1968b194ba75872d033d492f8575",
    "6687fd87755467e93aa91f1662fe0e7c5c52df90",
)


def matches_integration(root: Path, revision: str) -> bool:
    if not re.fullmatch(r"[0-9a-f]{40}", revision):
        return False
    def git(*args):
        return subprocess.run(["git", *args], cwd=root, capture_output=True, text=True)
    head = git("rev-parse", "--verify", "HEAD")
    state = git("status", "--porcelain", "--untracked-files=all")
    return (head.returncode == state.returncode == 0 and head.stdout.strip() == revision and
            not state.stdout and all(git("merge-base", "--is-ancestor", source, revision).returncode == 0
                                     for source in DELIVERIES))
