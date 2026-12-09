import assert from "node:assert/strict";

export function qualifyNodeCases(output, requiredNames) {
  const counts = {};
  for (const field of [
    "tests",
    "pass",
    "fail",
    "skipped",
    "cancelled",
    "todo",
  ]) {
    const values = [
      ...output.matchAll(new RegExp(`^# ${field} (\\d+)$`, "gm")),
    ];
    assert.equal(
      values.length,
      1,
      `Missing or duplicate TAP summary for ${field}`,
    );
    counts[field] = Number(values[0][1]);
  }
  const names = [...output.matchAll(/^ok \d+ - (.+)$/gm)].map(
    ([, name]) => name,
  );
  assert.deepEqual(
    counts,
    {
      tests: requiredNames.length,
      pass: requiredNames.length,
      fail: 0,
      skipped: 0,
      cancelled: 0,
      todo: 0,
    },
    "Every mandatory Node case must pass.",
  );
  assert.deepEqual(
    names.sort(),
    [...requiredNames].sort(),
    "Required Node case identities differ.",
  );
  return { ...counts, names };
}
