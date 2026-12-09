import assert from "node:assert/strict";
import { test } from "node:test";
import {
  resolvePublication,
  safeHttps,
  validateArtifact,
} from "../../src/config/publication.mjs";

import { cleanRelease } from "../content/release-fixture.mjs";

const validArtifact = {
  version: "v1.0.0",
  file: "orchestrix-example.tar.gz",
  channel: "archive",
  sha256: "b".repeat(64),
  install: "tar -xzf orchestrix-example.tar.gz",
};
test("the default build is a closed publication state", () => {
  const preview = resolvePublication(
    { ORCHESTRIX_CANONICAL_URL: cleanRelease.ORCHESTRIX_CANONICAL_URL },
    [validArtifact],
  );
  assert.equal(preview.mode, "private-preview");
  assert.equal(preview.indexable, false);
  assert.equal(preview.site, "");
  assert.deepEqual(preview.downloads, []);
});
test("pre-release ignores complete public metadata and artifacts", () => {
  const preview = resolvePublication(
    { ...cleanRelease, ORCHESTRIX_PUBLICATION: "pre-release" },
    [validArtifact],
  );
  assert.equal(preview.label, "Pre-release");
  assert.equal(preview.version, "");
  assert.equal(preview.indexable, false);
  assert.deepEqual(preview.downloads, []);
});
test("public mode fails closed when any independently required setting is absent", () => {
  for (const setting of Object.keys(cleanRelease).filter(
    (key) => key !== "ORCHESTRIX_PUBLICATION",
  )) {
    const env = { ...cleanRelease };
    delete env[setting];
    assert.throws(() => resolvePublication(env), undefined, setting);
  }
  assert.throws(
    () => resolvePublication({ ORCHESTRIX_PUBLICATION: "true" }),
    /mode/,
  );
});
test("approval is bound to exact version, revision and docs edition", () => {
  const wrong = [
    { ORCHESTRIX_VERSION: "v2.0.0" },
    { ORCHESTRIX_OWNER_APPROVAL: "true" },
    { ORCHESTRIX_RELEASE_REVISION: "z".repeat(40) },
    { ORCHESTRIX_DOCS_VERSION: "v1.0.1" },
    { ORCHESTRIX_REPOSITORY_PUBLIC: "false" },
  ];
  for (const update of wrong)
    assert.throws(
      () => resolvePublication({ ...cleanRelease, ...update }),
      /approved V1/,
    );
});
test("public base and canonical hostname are validated", () => {
  assert.equal(
    resolvePublication({
      ...cleanRelease,
      ORCHESTRIX_BASE_PATH: "/orchestrix/",
      ORCHESTRIX_CANONICAL_URL:
        "https://release-fixture.example.org/orchestrix/",
    }).base,
    "/orchestrix/",
  );
  for (const url of [
    "https://127.0.0.1/",
    "https://localhost/",
    "https://example.org/",
    "https://test.local/",
    "https://release-fixture.example.org/?q=1",
    "https://release-fixture.example.org/#test",
    "https://release-fixture.example.org/other/",
    "https://release-fixture.example.org:1234/",
  ]) {
    assert.throws(
      () =>
        resolvePublication({ ...cleanRelease, ORCHESTRIX_CANONICAL_URL: url }),
      /Canonical URL/,
    );
  }
  assert.throws(
    () => resolvePublication({ ORCHESTRIX_BASE_PATH: "/../" }),
    /slash-delimited/,
  );
});
test("unsafe external origins and credentials are rejected", () => {
  for (const path of [
    "javascript:alert(1)",
    "//host/path",
    "http://example.org/",
    "https://name:pass@example.org/",
    "https://example.org/%2e%2e",
    "https://example.org/\n",
  ]) {
    assert.throws(() => safeHttps(path), /HTTPS/);
  }
});
test("only approved same-version artifacts are attached to an explicitly public build", () => {
  const result = resolvePublication(cleanRelease, [
    validArtifact,
    { ...validArtifact, version: "v1.0.1" },
  ]);
  assert.equal(result.indexable, true);
  assert.equal(result.downloads.length, 1);
  assert.equal(
    result.downloads[0].url,
    "https://github.com/mmeshref/orchestrix/releases/download/v1.0.0/orchestrix-example.tar.gz",
  );
  assert.throws(
    () => resolvePublication(cleanRelease, [validArtifact, validArtifact]),
    /Duplicate/,
  );
});
test("rejects artifact traversal, unknown channels, and absent checksum or install command", () => {
  for (const invalid of [
    { file: "../artifact.zip" },
    { file: "a?x=bad" },
    { channel: "other" },
    { sha256: "" },
    { install: "" },
    { install: "<script>" },
  ]) {
    assert.throws(
      () => validateArtifact({ ...validArtifact, ...invalid }, "v1.0.0"),
      /Invalid approved/,
    );
  }
});
