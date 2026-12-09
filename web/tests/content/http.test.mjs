import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { test } from "node:test";

test("production static server responds with security headers, redirects and real 404s", async () => {
  const env = Object.fromEntries(
    Object.entries(process.env).filter(
      ([key]) => !key.startsWith("ORCHESTRIX_"),
    ),
  );
  const server = spawn(process.execPath, ["scripts/serve.mjs"], {
    env: { ...env, ORCHESTRIX_PORT: "0" },
    stdio: ["ignore", "pipe", "inherit"],
  });
  const stopped = once(server, "exit");
  try {
    const address = await Promise.race([
      once(server.stdout, "data").then(
        ([data]) => data.toString().match(/http:\/\/127\.0\.0\.1:\d+/)?.[0],
      ),
      stopped.then(([code]) => {
        throw new Error(`Static server exited ${code}`);
      }),
    ]);
    assert.ok(address);
    const page = await fetch(address);
    assert.equal(page.status, 200);
    assert.equal(
      page.headers.get("x-robots-tag"),
      "noindex, nofollow, nosnippet, noarchive",
    );
    assert.match(
      page.headers.get("content-security-policy"),
      /frame-ancestors 'none'/,
    );
    assert.match(
      page.headers.get("content-security-policy"),
      /script-src 'self'/,
    );
    assert.equal(page.headers.get("referrer-policy"), "no-referrer");
    assert.equal(page.headers.get("x-content-type-options"), "nosniff");
    assert.match(await page.text(), /Keep engineering in control/);
    const redirect = await fetch(
      address + "/architecture?view=scope&view=cost",
      {
        redirect: "manual",
      },
    );
    assert.equal(redirect.status, 308);
    assert.equal(
      redirect.headers.get("location"),
      "/architecture/?view=scope&view=cost",
    );
    const file = await fetch(address + "/site.js", { method: "HEAD" });
    assert.equal(file.status, 200);
    assert.match(file.headers.get("content-type"), /javascript/);
    assert.equal(await file.text(), "");
    const missing = await fetch(address + "/missing-page/");
    assert.equal(missing.status, 404);
    assert.match(await missing.text(), /Page not found/);
    const denied = await fetch(address + "/.git/config");
    assert.equal(denied.status, 404);
    assert.equal((await fetch(address, { method: "POST" })).status, 405);
  } finally {
    server.kill();
    await stopped;
  }
});
