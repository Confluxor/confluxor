import assert from "node:assert/strict";
import { test } from "node:test";
import { qualifyNodeCases } from "../../scripts/node-acceptance.mjs";
import { expectedMissingPageDiagnostic } from "../../scripts/browser-diagnostics.mjs";

test("Node acceptance requires every named case once with no skipped or cancelled results", () => {
  const tap =
    "ok 1 - alpha\nok 2 - beta\n1..2\n# tests 2\n# pass 2\n# fail 0\n# cancelled 0\n# skipped 0\n# todo 0\n";
  assert.deepEqual(qualifyNodeCases(tap, ["beta", "alpha"]).names, [
    "alpha",
    "beta",
  ]);
  for (const rejected of [
    tap.replace("ok 2 - beta", "ok 2 - alpha"),
    tap.replace("ok 2 - beta", "ok 2 - replacement"),
    tap.replace("# skipped 0", "# skipped 1"),
    tap.replace("# cancelled 0", "# cancelled 1"),
    tap.replace("# todo 0", "# todo 1"),
    tap.replace("# fail 0", "# fail 1"),
    tap.replace("# tests 2", "# tests 1"),
    tap.replace("# pass 2", "# pass 1"),
    tap.replace("# pass 2", ""),
    tap + "# pass 2\n",
  ])
    assert.throws(() => qualifyNodeCases(rejected, ["alpha", "beta"]));
});

test("only a matching missing-page browser diagnostic is expected", () => {
  const url = "http://127.0.0.1:4175/missing-page/";
  const message = {
    url,
    text: "Failed to load resource: the server responded with a status of 404 (Not Found)",
  };
  assert.equal(expectedMissingPageDiagnostic(message, url, true), true);
  assert.equal(expectedMissingPageDiagnostic(message, url, false), false);
  assert.equal(
    expectedMissingPageDiagnostic(
      { ...message, url: url + "site.js" },
      url,
      true,
    ),
    false,
  );
  assert.equal(
    expectedMissingPageDiagnostic(
      { ...message, text: "Application exception 404" },
      url,
      true,
    ),
    false,
  );
});
