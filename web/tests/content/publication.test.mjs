import assert from "node:assert/strict";
import { once } from "node:events";
import { spawn, spawnSync } from "node:child_process";
import {
  cpSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { join, resolve } from "node:path";
import { test } from "node:test";
import { checkOutput } from "../../scripts/check-output.mjs";
import { resolvePublication } from "../../src/config/publication.mjs";
import { cleanRelease } from "./release-fixture.mjs";

function build(input) {
  mkdirSync(".reports/prelaunch", { recursive: true });
  const directory = mkdtempSync(".reports/prelaunch/publication-");
  const env = Object.fromEntries(
    Object.entries(process.env).filter(
      ([key]) => !key.startsWith("ORCHESTRIX_"),
    ),
  );
  const args = ["scripts/astro.mjs", "build", "--outDir", directory];
  const result = spawnSync(process.execPath, args, {
    encoding: "utf8",
    env: { ...env, ...input },
  });
  return {
    ...result,
    directory,
    remove: () => rmSync(directory, { recursive: true, force: true }),
  };
}

test("explicit public mode with missing release authority fails the real build", () => {
  const result = build({ ORCHESTRIX_PUBLICATION: "public-release" });
  try {
    assert.notEqual(result.status, 0);
    assert.match(
      result.stderr + result.stdout,
      /Public build requires the approved V1 tag and revision/,
    );
  } finally {
    result.remove();
  }
});
test("pre-release ignores canonical input and hides downloads in actual output", () => {
  const input = { ...cleanRelease, ORCHESTRIX_PUBLICATION: "pre-release" };
  const result = build(input);
  try {
    assert.equal(result.status, 0, result.stderr + result.stdout);
    checkOutput(result.directory, resolvePublication(input));
    assert.match(
      readFileSync(join(result.directory, "releases/index.html"), "utf8"),
      /Confluxor V1 is pending public release approval/,
    );
  } finally {
    result.remove();
  }
});
test("approved fixture builds static metadata and links under a GitHub Pages-style subpath", () => {
  const input = {
    ...cleanRelease,
    ORCHESTRIX_BASE_PATH: "/orchestrix/",
    ORCHESTRIX_CANONICAL_URL: "https://confluxor.io/orchestrix/",
  };
  const result = build(input);
  try {
    assert.equal(result.status, 0, result.stderr + result.stdout);
    checkOutput(result.directory, resolvePublication(input));
    const page = readFileSync(join(result.directory, "index.html"), "utf8");
    assert.match(page, /type="application\/ld\+json"/);
    assert.match(
      page,
      /property="og:image" content="https:\/\/confluxor\.io\/orchestrix\/images\/share\.png"/,
    );
    assert.doesNotMatch(page, /View private source/);
  } finally {
    result.remove();
  }
});

test("pre-launch output is discoverable and only source and contributions are available", () => {
  const input = { ORCHESTRIX_PUBLICATION: "public-prelaunch" };
  const result = build(input);
  try {
    assert.equal(result.status, 0, result.stderr + result.stdout);
    checkOutput(result.directory, resolvePublication(input));
    const read = (file) => readFileSync(join(result.directory, file), "utf8");
    for (const [page, keys] of Object.entries({
      installation: [
        "source",
        "installation",
        "homebrew",
        "packages",
        "containers",
        "downloads",
      ],
      contributing: ["contributing"],
      releases: ["artifacts"],
      portal: ["screenshots"],
      docs: ["documentation"],
    })) {
      const html = read(page + "/index.html");
      for (const key of keys) {
        const entry = html.match(
          new RegExp('<li data-resource="' + key + '"[^>]*>(.*?)</li>', "s"),
        );
        assert.ok(entry, page + "/" + key);
        assert.match(
          entry[1],
          ["source", "contributing"].includes(key)
            ? /Available/
            : /Coming Soon/,
        );
        assert.doesNotMatch(entry[1], /<(?:button|a)\b/);
      }
    }
    assert.match(
      read("index.html"),
      /property="og:url" content="https:\/\/confluxor.io\/"/,
    );
    assert.match(read("index.html"), /"@type":"WebSite"/);
    assert.match(
      read("index.html"),
      /Orchestrate AI\.\s*<span[^>]*>Keep engineering in control\./,
    );
    const roadmap = read("roadmap/index.html");
    const horizons = [
      ["v1", "V1.0 capabilities · Governed engineering"],
      ["v2", "V2 · Distributed execution"],
      ["v3", "V3 · AI change governance"],
      ["v4", "V4 · AI augmentation and continuous improvement"],
    ];
    for (const [anchor, title] of horizons) {
      const section = roadmap.match(
        new RegExp(`<section[^>]* id="${anchor}"[^>]*>(.*?)</section>`, "s"),
      )?.[1];
      assert.ok(section, anchor);
      assert.equal(section.match(/<h2\b[^>]*>(.*?)<\/h2>/s)?.[1], title);
      assert.ok(roadmap.includes(`href="#${anchor}"`), anchor);
    }
    assert.match(roadmap, /Hosted tasks use remote\s+repositories/);
    assert.match(roadmap, /no access to a developer.s local working tree/);
    assert.match(
      roadmap,
      /Planned V2 allows a local or hosted Confluxor orchestrator/,
    );
    assert.match(roadmap, /Authorised developer environments/);
    assert.match(roadmap, /Managed remote execution/);
    const artwork = roadmap.match(
      /<details\b[^>]*>\s*<summary\b[^>]*>Original pre-launch artwork<\/summary>(.*?)<\/details>/s,
    )?.[1];
    assert.ok(artwork);
    for (const stage of ["v1", "v2", "v3"]) {
      const link = new RegExp(
        `href="/assets/[a-f0-9]{64}/diagrams/roadmap-${stage}\\.png"`,
      );
      assert.match(artwork, link);
    }
    assert.match(roadmap, /href="\/features\/#policy-routing"/);
    const features = read("features/index.html");
    assert.match(features, /id="policy-routing"/);
    assert.match(
      features,
      /src="\/assets\/[a-f0-9]{64}\/diagrams\/policy-routing\.svg"/,
    );
    const portal = read("portal/index.html");
    assert.equal(
      (portal.match(/Design preview with synthetic data/g) ?? []).length,
      2,
    );
    assert.match(portal, /portal-admin[\w.-]*\.png/);
    assert.match(portal, /portal-user[\w.-]*\.png/);
    assert.doesNotMatch(portal, /portal-(?:admin|user)\.svg/);
    for (const path of [
      "index.html",
      "architecture/index.html",
      "cli/index.html",
      "configuration/index.html",
      "contributing/index.html",
      "docs/index.html",
      "features/index.html",
      "getting-started/index.html",
      "installation/index.html",
      "observability/index.html",
      "portal/index.html",
      "releases/index.html",
      "roadmap/index.html",
      "security/index.html",
      "404.html",
    ]) {
      assert.doesNotMatch(
        read(path),
        /\bV(?:0[6-9]|10|11)(?:\.\d+)?\b|qualification pending|acceptance pending|scoped development results/i,
        path,
      );
    }
    assert.doesNotMatch(read("cli/index.html"), /<pre\b|data-copy=/);
    const setup = read("installation/index.html");
    assert.equal(setup.match(/<pre\b/g)?.length, 4);
    assert.match(setup, /python -I -B scripts\/check-portable.py check/);
    assert.match(setup, /--profile practice prepare --rehearsal/);
    assert.match(
      read("robots.txt"),
      /Allow: \/\nSitemap: https:\/\/confluxor.io\/sitemap.xml/,
    );
  } finally {
    result.remove();
  }
});

test("pre-launch HTTP serves verified public bytes, headers and a real error page", async () => {
  const input = { ORCHESTRIX_PUBLICATION: "public-prelaunch" };
  const result = build(input);
  let server;
  let stopped;
  try {
    assert.equal(result.status, 0, result.stderr + result.stdout);
    server = spawn(process.execPath, ["scripts/serve.mjs"], {
      env: {
        ...process.env,
        ...input,
        ORCHESTRIX_SERVE_DIR: result.directory,
        ORCHESTRIX_PORT: "0",
      },
      stdio: ["ignore", "pipe", "inherit"],
    });
    stopped = once(server, "exit");
    const address = await Promise.race([
      once(server.stdout, "data").then(
        ([chunk]) => chunk.toString().match(/http:\/\/127\.0\.0\.1:\d+/)?.[0],
      ),
      stopped.then(() => {
        throw new Error("Public fixture listener failed");
      }),
    ]);
    assert.ok(address);
    const home = await fetch(address);
    assert.equal(home.status, 200);
    assert.equal(home.headers.has("x-robots-tag"), false);
    const html = await home.text();
    const script = html.match(/src="(\/assets\/[a-f0-9]{64}\/site\.js)"/)?.[1];
    assert.ok(script);
    const js = await fetch(address + script);
    assert.equal(js.status, 200);
    assert.match(js.headers.get("content-type"), /javascript/);
    assert.equal(
      await js.text(),
      readFileSync(join(result.directory, script), "utf8"),
    );
    for (const privatePath of [
      "/.git/config",
      "/infra/terraform.tfstate",
      "/branding/",
      "/unavailable/",
    ]) {
      const error = await fetch(address + privatePath);
      assert.equal(error.status, 404, privatePath);
      assert.equal(
        error.headers.get("content-security-policy"),
        home.headers.get("content-security-policy"),
      );
      assert.match(await error.text(), /Page not found/);
    }
  } finally {
    server?.kill();
    if (stopped) await stopped;
    result.remove();
  }
});

test("an unconfirmed or elapsed target changes the real homepage without opening product channels", () => {
  mkdirSync(".reports/prelaunch", { recursive: true });
  const root = mkdtempSync(".reports/prelaunch/launch-fixture-");
  try {
    for (const path of [
      "src",
      "public",
      "astro.config.mjs",
      "scripts/fingerprint.mjs",
      "brand/primary.svg",
    ]) {
      cpSync(path, join(root, path), { recursive: true });
    }
    // Keep each fixture self-contained. Vite resolves the locked packages from the enclosing web root.
    writeFileSync(join(root, "package.json"), '{"type":"module"}');
    const input = { ORCHESTRIX_PUBLICATION: "public-prelaunch" };
    const env = Object.fromEntries(
      Object.entries(process.env).filter(
        ([key]) => !key.startsWith("ORCHESTRIX_"),
      ),
    );
    for (const target of [null, "2001-01-01T00:00:00Z"]) {
      writeFileSync(
        join(root, "src/config/launch.json"),
        JSON.stringify({ target, timeZone: "Europe/London" }),
      );
      const result = spawnSync(
        process.execPath,
        [resolve("scripts/astro.mjs"), "build", "--root", resolve(root)],
        { encoding: "utf8", env: { ...env, ...input } },
      );
      assert.equal(result.status, 0, result.stderr + result.stdout);
      const dist = join(root, "dist");
      checkOutput(dist, resolvePublication(input));
      const html = readFileSync(join(dist, "index.html"), "utf8");
      if (target === null) {
        assert.match(html, /awaits confirmation/);
        assert.doesNotMatch(html, /data-target=/);
      } else {
        assert.match(html, /datetime="2001-01-01T00:00:00Z"/);
        assert.match(html, /Release is pending final approval/);
      }
      assert.match(
        readFileSync(join(dist, "releases/index.html"), "utf8"),
        /Coming Soon/,
      );
    }
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
