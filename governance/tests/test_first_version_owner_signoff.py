import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import github_gate as gate


class OwnerSignoffTests(unittest.TestCase):
    def test_owner_dispatch_and_denials(self):
        scope = gate.approval_scope(10, 3, 20, "base", "head", [])
        repo = "mmeshref/orchestrix"
        with tempfile.TemporaryDirectory() as directory:
            event = Path(directory) / "event"
            summary = Path(directory) / "summary"
            env = dict(ORCHESTRIX_FIRST_VERSION_SIGNOFF="enabled", GITHUB_EVENT_NAME="workflow_dispatch",
                       GITHUB_REPOSITORY_OWNER_ID="42", GITHUB_ACTOR_ID="42", GITHUB_ACTOR="owner",
                       GITHUB_TRIGGERING_ACTOR="owner", GITHUB_RUN_ATTEMPT="1",
                       GITHUB_EVENT_PATH=str(event), GITHUB_STEP_SUMMARY=str(summary))
            with patch.dict(os.environ, env, clear=True), patch.object(gate, "pages", return_value=[]) as releases:
                def allowed(candidate=scope):
                    return gate.owner_signoff(repo, {42}, 42, candidate, "reader")

                inputs = dict(signoff_reason="Verified changes", signoff_scope=gate.scope_digest(scope))
                event.write_text(json.dumps(dict(inputs=inputs)))
                self.assertTrue(allowed())
                self.assertIn("Verified changes", summary.read_text())
                for field in ("base", "head", "repository_id", "pull_request", "pull_request_id", "changes"):
                    self.assertFalse(allowed(dict(scope, **{field: "changed"})))
                self.assertFalse(gate.owner_signoff(repo, {43}, 42, scope, "reader"))
                self.assertFalse(gate.owner_signoff(repo, {43}, 43, scope, "reader"))
                for key, value in dict(GITHUB_ACTOR_ID="43", GITHUB_RUN_ATTEMPT="2",
                                       GITHUB_TRIGGERING_ACTOR="other", GITHUB_EVENT_NAME="pull_request_target",
                                       ORCHESTRIX_FIRST_VERSION_SIGNOFF="").items():
                    with patch.dict(os.environ, {key: value}):
                        self.assertFalse(allowed())
                releases.return_value = [dict(draft=False, prerelease=False)]
                self.assertFalse(allowed())
                releases.return_value = [dict(draft=False, prerelease=True)]
                self.assertTrue(allowed())
                event.write_text(json.dumps(dict(inputs=dict(inputs, signoff_reason=" "))))
                self.assertFalse(allowed())


if __name__ == "__main__":
    unittest.main()
