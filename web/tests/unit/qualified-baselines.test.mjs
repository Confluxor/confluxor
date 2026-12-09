import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { test } from "node:test";

test("the eleven owner-qualified native images retain their original bytes", () => {
  const manifest = readFileSync("tests/visual/qualified-6687fd8.sha256", "utf8")
    .trim()
    .split("\n");
  assert.equal(manifest.length, 11);
  const paths = new Set();
  for (const line of manifest) {
    const [digest, path] = line.split("  ");
    assert.match(
      path,
      /^tests\/visual\/baselines\/darwin-arm64\/[a-z-]+\.png$/,
    );
    paths.add(path);
    assert.equal(
      createHash("sha256").update(readFileSync(path)).digest("hex"),
      digest,
      path,
    );
  }
  assert.equal(paths.size, 11);
});
