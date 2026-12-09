import assert from "node:assert/strict";
import { test } from "node:test";
import {
  resourceAvailability,
  resources,
} from "../../src/config/availability.mjs";
import { resolvePublication } from "../../src/config/publication.mjs";
import { cleanRelease } from "../content/release-fixture.mjs";

test("even complete release settings cannot open a pre-launch resource", () => {
  const site = resolvePublication({
    ...cleanRelease,
    ORCHESTRIX_CANONICAL_URL: "https://confluxor.io/",
    ORCHESTRIX_PUBLICATION: "public-prelaunch",
  });
  assert.equal(site.repository, "");
  assert.equal(site.indexable, true);
  assert.equal(site.site, "https://confluxor.io/");
  for (const key of Object.keys(resources))
    assert.equal(resourceAvailability(key, site).available, false, key);
  assert.throws(() => resourceAvailability("unknown", site));
});

test("pre-launch rejects a conflicting canonical origin or deployment prefix", () => {
  for (const override of [
    { ORCHESTRIX_BASE_PATH: "/private/" },
    { ORCHESTRIX_CANONICAL_URL: "https://www.confluxor.io/" },
  ]) {
    assert.throws(
      () =>
        resolvePublication({
          ORCHESTRIX_PUBLICATION: "public-prelaunch",
          ...override,
        }),
      /canonical apex/,
    );
  }
});
