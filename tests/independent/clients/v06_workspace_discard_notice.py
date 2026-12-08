"""Verify the historical discard announcement and isolation across workspace/session changes."""
from pathlib import Path
import subprocess
import unittest

ROOT = Path(__file__).resolve().parents[3]
SCENARIO = r'''
const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const source = fs.readFileSync("src/Orchestrix.Worker/Management/TeamPortal.cs", "utf8");
const script = source.split('public const string Script = """\n')[1].split('\n        """;')[0];
const nodes = new Map();
const calls = [];
function el(id) {
  if (!nodes.has(id)) nodes.set(id, {
    value: "", textContent: "", children: [],
    addEventListener(name, handler) { this[name] = handler; },
    replaceChildren(...children) { this.children = children; },
    append(...children) { this.children.push(...children); }
  });
  return nodes.get(id);
}
const context = vm.createContext({
  document: {getElementById: el, createElement: () => el(Symbol())},
  window: {addEventListener() {}}, URL, URLSearchParams, TextEncoder, TextDecoder, AbortSignal,
  fetch: () => new Promise(resolve => calls.push(resolve))
});
vm.runInContext(script, context);
const first = "00000000-0000-0000-0000-000000000001";
const second = "00000000-0000-0000-0000-000000000002";
const reply = (index, body, status = 200) => calls[index](new Response(JSON.stringify(body), {status}));
async function select(workspace, call) {
  el("workspace").value = workspace;
  const selecting = el("select-workspace").click();
  reply(call, {});
  await selecting;
}
(async () => {
  vm.runInContext("bearer='synthetic'", context);
  await select(first, 0);
  const old = el("tasks").click();
  await select(second, 2);
  const selected = el("results").children[0];
  reply(1, [{displayName:"previous workspace"}]);
  await old;
  assert.equal(el("results").children[0], selected);
  assert.equal(el("status").textContent, "Workspace selected.");
  assert.match(el("workspace-notice").textContent, /response discarded/);

  const current = el("tasks").click();
  el("logout").click();
  reply(3, {}, 401);
  await current;
  assert.equal(el("workspace-notice").textContent, "");
  assert.equal(el("status").textContent, "Signed out. Session data cleared.");
  assert.equal(el("results").children.length, 0);
})().catch(() => { process.exitCode = 1; });
'''


class WorkspaceDiscardNotice(unittest.TestCase):
    def test_old_workspace_announced_without_mutating_current_scope(self):
        result = subprocess.run(["node", "-e", SCENARIO], cwd=ROOT, capture_output=True, timeout=20)
        self.assertEqual(0, result.returncode, "Workspace discard announcement or session isolation failed")
