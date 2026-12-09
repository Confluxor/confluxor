import assert from "node:assert/strict";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";

const json = (path) => JSON.parse(readFileSync(path, "utf8"));
const manifest = json("package.json");
const lock = json("package-lock.json");
assert.equal(lock.lockfileVersion, 3);
assert.equal(lock.name, manifest.name);
assert.equal(lock.packages[""].version, manifest.version);
assert.deepEqual(lock.packages[""].devDependencies, manifest.devDependencies);
assert.equal(
  manifest.dependencies,
  undefined,
  "All npm dependencies are build/test only",
);
for (const [name, version] of Object.entries(manifest.devDependencies)) {
  assert.match(version, /^\d+\.\d+\.\d+$/);
  assert.equal(lock.packages[`node_modules/${name}`].version, version);
}
const inventory = Object.entries(lock.packages)
  .filter(([name]) => name)
  .map(([name, pkg]) => {
    assert.equal(pkg.dev, true, name);
    assert.match(pkg.resolved, /^https:\/\/registry\.npmjs\.org\//);
    assert.match(pkg.integrity, /^sha(512|1)-[A-Za-z0-9+/]+=*$/);
    assert.equal(typeof pkg.license, "string", name);
    return {
      name,
      version: pkg.version,
      license: pkg.license,
      registry: pkg.resolved,
      integrity: pkg.integrity,
    };
  });
mkdirSync(".reports/prelaunch", { recursive: true });
writeFileSync(
  ".reports/prelaunch/dependencies.json",
  JSON.stringify(inventory, null, 2) + "\n",
);
console.log(
  `${inventory.length} locked build/test packages with registry URLs, integrity and declared licences`,
);
