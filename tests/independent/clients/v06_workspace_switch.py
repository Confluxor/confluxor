"""Exercise shipped portal state against overlapping membership requests without a browser dependency."""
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
class Element {
  value = ""; textContent = ""; children = []; handlers = {};
  addEventListener(name, handler) { this.handlers[name] = handler; }
  replaceChildren(...children) { this.children = children; }
  append(...children) { this.children.push(...children); }
}
const nodes = new Map();
const el = id => {
  if (!nodes.has(id)) nodes.set(id, new Element());
  return nodes.get(id);
};
const calls = [];
const context = vm.createContext({
  document: {getElementById: el, createElement: () => new Element()},
  window: {addEventListener() {}}, URL, URLSearchParams, AbortSignal, TextEncoder, TextDecoder,
  fetch: (url, options) => new Promise(resolve => calls.push({url, options, resolve})),
});
const run = code => vm.runInContext(code, context);
run(script);
const select = async value => {
  el("workspace").value = value;
  await el("select-workspace").handlers.click();
};
const respond = (index, status) => calls[index].resolve(new Response("{}", {status}));
const first = "00000000-0000-0000-0000-000000000001";
const second = "00000000-0000-0000-0000-000000000002";
(async () => {
  run("bearer='synthetic';review={};approved={};credit={};question={};el('digest').value='stale';");
  const oldSelection = select(first);
  assert.equal(run("workspace"), null);
  assert.equal(el("digest").value, "");
  assert.equal(run("[review,approved,question,credit].every(value => value === null)"), true);
  await el("balance").handlers.click();
  assert.equal(calls.length, 1, "no workspace request before the membership response");
  const newSelection = select(second);
  assert.equal(calls.length, 2);
  assert.ok(calls[1].url.includes(second));
  respond(1, 200);
  await newSelection;
  respond(0, 401);
  await oldSelection;
  assert.equal(run("workspace"), second);
  assert.equal(run("bearer"), "synthetic");
  assert.equal(el("status").textContent, "Workspace selected.");

  const currentRequest = el("balance").handlers.click();
  el("logout").handlers.click();
  respond(2, 200);
  await currentRequest;
  assert.equal(el("status").textContent, "Signed out. Session data cleared.");
  assert.equal(el("results").children.length, 0);
  assert.equal(run("workspace"), null);
  assert.equal(run("bearer"), null);

  run("bearer='synthetic'");
  const revoked = select(second);
  respond(3, 401);
  await revoked;
  assert.equal(run("bearer"), null);
  assert.match(el("status").textContent, /Sign in again/);
})().catch(error => { console.error(error); process.exitCode = 1; });
'''


class WorkspaceSwitch(unittest.TestCase):
    def test_overlapping_selection_and_logout(self):
        result = subprocess.run(["node", "-e", SCENARIO], cwd=ROOT, capture_output=True, text=True, timeout=15)
        self.assertEqual(0, result.returncode, result.stderr)
