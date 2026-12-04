"""Trusted GitHub Actions entry point. Fetch candidate Git objects without a checkout."""

from base64 import b64encode
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import HTTPRedirectHandler, Request, build_opener

sys.path.insert(0, str(Path(__file__).resolve().parent))
from integrity import APPROVAL_PREFIX, CHECK, approval_scope, authorised, changes, commit_tree, git


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def api(path, token, *, method="GET", body=None):
    request = Request(
        "https://api.github.com" + path, method=method,
        data=None if body is None else json.dumps(body).encode(),
        headers={
            "Authorization": "Bearer " + token,
            "Accept": "application/vnd.github+json",
            "Content-Type": "application/json",
            "X-GitHub-Api-Version": "2022-11-28",
        },
    )
    with build_opener(NoRedirect).open(request, timeout=25) as response:
        return json.load(response)


def pages(path, token, **filters):
    for page in range(1, 101):
        query = urlencode(dict(filters, per_page=100, page=page))
        entries = api(f"{path}?{query}", token)
        yield from entries
        if len(entries) < 100:
            return
    raise ValueError("GitHub pagination bound exceeded")


def get_objects(repo, number, token, directory):
    basic = b64encode(f"x-access-token:{token}".encode("ascii")).decode("ascii")
    config = {
        "GIT_CONFIG_COUNT": "1",
        "GIT_CONFIG_KEY_0": "http.https://github.com/.extraheader",
        "GIT_CONFIG_VALUE_0": "Authorization: Basic " + basic,
        "GIT_TERMINAL_PROMPT": "0",
        "GIT_CONFIG_NOSYSTEM": "1",
        "GIT_CONFIG_GLOBAL": os.devnull,
    }
    subprocess.run(["git", "init", "--quiet", "--bare", "--template=", str(directory)], check=True)
    environment = {key: value for key, value in os.environ.items()
                   if key not in {"PUBLISHER_TOKEN", "READER_TOKEN"}}
    subprocess.run(
        ["git", "--no-replace-objects", "-C", str(directory), "-c", "http.followRedirects=false",
         "fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--depth=1",
         f"https://github.com/{repo}.git", "refs/heads/main:refs/source/base",
         f"refs/pull/{number}/head:refs/source/head",
         f"refs/pull/{number}/merge:refs/source/merge"],
        env={**environment, **config}, check=True,
    )
    return tuple(git(directory, "rev-parse", ref).strip().decode("ascii")
                 for ref in ("refs/source/base", "refs/source/head", "refs/source/merge"))


def pull_snapshot(pr, repo_id, number):
    if (pr["base"]["repo"]["id"] != repo_id or pr["base"]["ref"] != "main"
            or pr["number"] != number or pr["state"] != "open"):
        raise ValueError("pull request must be open and target this repository's main branch")
    if pr["mergeable"] is not True or not pr["merge_commit_sha"]:
        raise ValueError("GitHub has no mergeable test result for this pull request")
    return pr["id"], pr["base"]["sha"], pr["head"]["sha"], pr["merge_commit_sha"], pr["user"]["id"]


def await_merge_snapshot(pr_path, reader, repo_id, number):
    # GitHub calculates mergeability asynchronously after a new PR or push.
    for attempt in range(8):
        if attempt:
            time.sleep(2)
        pr = api(pr_path, reader)
        if pr.get("mergeable") is not None:
            return pull_snapshot(pr, repo_id, number)
    raise ValueError("GitHub has not computed the test merge yet")


def protected_merge_changes(objects, base, head, merge):
    headers = git(objects, "cat-file", "commit", merge).split(b"\n\n", 1)[0].splitlines()
    parents = [line[7:].decode("ascii") for line in headers if line.startswith(b"parent ")]
    if parents != [base, head]:
        raise ValueError("test merge does not bind the evaluated base and head")
    trusted = commit_tree(objects, base)
    delta = changes(trusted, commit_tree(objects, head))
    if delta != changes(trusted, commit_tree(objects, merge)):
        raise ValueError("test merge and proposed head differ in protected changes")
    return delta


def scope_digest(scope):
    encoded = json.dumps(scope, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(encoded).hexdigest()


def owner_signoff(repository, operators, author, scope, reader):
    if (os.environ.get("ORCHESTRIX_FIRST_VERSION_SIGNOFF") != "enabled"
            or repository != "mmeshref/orchestrix"
            or os.environ.get("GITHUB_EVENT_NAME") != "workflow_dispatch"
            or operators != {author}
            or str(author) != os.environ.get("GITHUB_REPOSITORY_OWNER_ID")
            or str(author) != os.environ.get("GITHUB_ACTOR_ID")
            or os.environ.get("GITHUB_TRIGGERING_ACTOR") != os.environ.get("GITHUB_ACTOR")
            or os.environ.get("GITHUB_RUN_ATTEMPT") != "1"):
        return False
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_bytes())
    inputs = event.get("inputs", {})
    reason = inputs.get("signoff_reason", "").strip()
    if not reason or inputs.get("signoff_scope") != scope_digest(scope):
        return False
    if any(not release["draft"] and not release["prerelease"]
           for release in pages(f"/repos/{repository}/releases", reader)):
        return False
    with Path(os.environ["GITHUB_STEP_SUMMARY"]).open("a", encoding="utf-8") as summary:
        summary.write("\nFirst-version owner sign-off accepted. Reason (JSON):\n\n")
        summary.write("    " + json.dumps(reason, ensure_ascii=True) + "\n")
    return True


def evaluate(repository, repo_id, number, reader, operators, snapshot):
    prefix = f"/repos/{repository}"
    pr_path = f"{prefix}/pulls/{number}"
    pr_id, base, head, merge, author = snapshot
    if base != os.environ["GITHUB_SHA"]:
        raise ValueError("main advanced since this workflow was queued; dispatch on current main")

    with tempfile.TemporaryDirectory() as temp:
        objects = Path(temp)
        if get_objects(repository, number, reader, objects) != (base, head, merge):
            raise ValueError("Git refs changed during evaluation")
        delta = protected_merge_changes(objects, base, head, merge)

    if not delta:
        passed, message = True, "No protected paths changed."
    else:
        scope = approval_scope(repo_id, number, pr_id, base, head, delta)
        review_template = APPROVAL_PREFIX + json.dumps(
            dict(scope, reason="REPLACE WITH THE OPERATOR'S REASON"), indent=2,
        )
        with Path(os.environ["GITHUB_STEP_SUMMARY"]).open("a", encoding="utf-8") as summary:
            summary.write(f"Exact scope SHA-256: `{scope_digest(scope)}`\n\n")
            summary.write("### Protected change approval scope\n\n")
            if len(review_template.encode()) <= 60000:
                summary.write("Copy the review body below and replace the reason.\n\n")
                summary.write(f"~~~text\n{review_template}\n~~~\n")
            else:
                summary.write("The review body exceeds the supported size. Split the change.\n")
        reviews = pages(f"{pr_path}/reviews", reader)
        passed = authorised(scope, reviews, operators, author)
        signed = not passed and owner_signoff(repository, operators, author, scope, reader)
        passed = passed or signed
        if passed and any(
            other["number"] != number and other["head"]["sha"] == head
            for other in pages(f"{prefix}/pulls", reader, state="open", base="main")
        ):
            passed = False
            message = "An approved head may be used by only one open pull request targeting main."
        elif signed:
            message = "Exact protected changes signed off by the repository owner for the first version."
        else:
            message = ("Exact protected changes approved by an authorised operator." if passed
                       else "Protected changes require exact approval. See the trusted job summary.")

    return passed, message


def main():
    repository = os.environ["GITHUB_REPOSITORY"]
    if not re.fullmatch(r"[a-zA-Z0-9_.-]+/[a-zA-Z0-9_.-]+", repository):
        raise ValueError("invalid repository name")
    if os.environ["GITHUB_REF"] != "refs/heads/main":
        raise ValueError("trusted gate must run from main")
    repo_id = int(os.environ["GITHUB_REPOSITORY_ID"])
    if repo_id != int(os.environ["ORCHESTRIX_REPOSITORY_ID"]):
        raise ValueError("configured repository ID does not match the running repository")
    operators = {int(value.strip()) for value in os.environ["ORCHESTRIX_OPERATOR_IDS"].split(",")}
    if min(operators) <= 0:
        raise ValueError("authorised human operator IDs are required")
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_bytes())
    number = int(event["number"] if os.environ["GITHUB_EVENT_NAME"] == "pull_request_target"
                 else event["inputs"]["pull_request"])
    if number <= 0:
        raise ValueError("invalid pull request number")
    reader = os.environ["READER_TOKEN"]
    publisher = os.environ["PUBLISHER_TOKEN"]
    prefix = f"/repos/{repository}"
    snapshot = await_merge_snapshot(f"{prefix}/pulls/{number}", reader, repo_id, number)
    _, base, head, merge, _ = snapshot
    details_url = f"https://github.com/{repository}/actions/runs/{int(os.environ['GITHUB_RUN_ID'])}"
    check = api(f"{prefix}/check-runs", publisher, method="POST", body={
        "name": CHECK, "head_sha": merge, "status": "in_progress", "details_url": details_url,
        "external_id": f"{repo_id}:{number}:{base}:{head}",
    })
    try:
        passed, message = evaluate(repository, repo_id, number, reader, operators, snapshot)
        if pull_snapshot(api(f"{prefix}/pulls/{number}", reader), repo_id, number) != snapshot:
            raise ValueError("pull request changed during evaluation")
    except (KeyError, OSError, ValueError, subprocess.CalledProcessError):
        passed, message = False, "Integrity evaluation could not establish a stable trusted result."
    api(f"{prefix}/check-runs/{int(check['id'])}", publisher, method="PATCH", body={
        "status": "completed", "conclusion": "success" if passed else "failure",
        "output": {"title": CHECK, "summary": message},
    })
    print(message)
    return int(not passed)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (HTTPError, URLError, OSError, ValueError, KeyError, subprocess.CalledProcessError):
        # API responses and subprocess exceptions may contain request details.
        sys.exit("Unable to publish a trusted integrity result. Check workflow configuration.")
