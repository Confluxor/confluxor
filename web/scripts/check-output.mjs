import { createHash } from "node:crypto";
import assert from "node:assert/strict";
import { mkdirSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { join, relative, sep } from "node:path";
import { gzipSync } from "node:zlib";
import { parse } from "parse5";
import { resolvePublication } from "../src/config/publication.mjs";
import { routes } from "../src/content/routes.mjs";
import { deployments } from "../src/content/product.ts";

export const budgets = {
  initialGzip: 22_000,
  javascriptGzip: 2_500,
  cssGzip: 6_500,
  largestImage: 150_000,
  largestDiagram: 1_000_000,
  largestPage: 45_000,
  total: 3_000_000,
};
const diagrams = [
  "system",
  "workflow",
  "governance",
  "signals",
  "policy-routing",
  ...deployments.map(({ id }) => id),
];
const leak =
  /(?:\/Users\/|\/home\/|\/private\/tmp\/|\/var\/folders\/|[A-Z]:\\Users\\|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|AKIA[A-Z0-9]{16}|sk-(?:proj-)?[A-Za-z0-9_-]{24,}|docs\/(?:audit|verification|development)\/|product-reference\/|private-v1-autonomous|\bdcf70bbb828b9ea9cdd0004fffb6576071ab81de\b)/i;
const fakeClaims =
  /production[- ]ready|independently certified|security[- ]audited|guaranteed productivity/i;
const serviceOrigin = "https://orchestrix-static.invalid";
const size = (data) => data.length;
const gzip = (data) => gzipSync(data, { level: 9 }).length;

function* elements(node) {
  if (node.tagName) yield node;
  for (const child of node.childNodes ?? []) yield* elements(child);
}
export function checkOutput(
  root = "dist",
  config = resolvePublication(process.env),
) {
  const files = readdirSync(root, {
    recursive: true,
    withFileTypes: true,
  }).filter((item) => item.isFile());
  const outputs = new Map(
    files.map((file) => {
      const path = relative(root, join(file.parentPath, file.name))
        .split(sep)
        .join("/");
      return [path, readFileSync(`${root}/${path}`)];
    }),
  );
  const expectedPages = new Set([
    ...routes.map(([path]) => path + "index.html"),
    "404.html",
  ]);
  const publicAssets = new Map();
  if (config.mode === "public-prelaunch") {
    for (const [file, bytes] of outputs) {
      if (!file.startsWith("assets/")) continue;
      const [, digest, ...parts] = file.split("/");
      assert.equal(
        createHash("sha256").update(bytes).digest("hex"),
        digest,
        file,
      );
      const original = parts.join("/");
      assert.ok(
        !publicAssets.has(original),
        `Ambiguous asset name: ${original}`,
      );
      publicAssets.set(original, file);
    }
  }
  const assetName = (path) => {
    if (config.mode !== "public-prelaunch") return path;
    assert.ok(publicAssets.has(path), `Missing immutable asset: ${path}`);
    return publicAssets.get(path);
  };
  const expectedAssets = new Set([
    "robots.txt",
    ".nojekyll",
    ...[
      "mark.svg",
      "site.js",
      "countdown.js",
      "images/share.svg",
      "diagrams/roadmap-v1.png",
      "diagrams/roadmap-v2.png",
      "diagrams/roadmap-v3.png",
      "images/share.png",
      "images/portal-admin.png",
      "images/portal-user.png",
      ...diagrams.map((id) => `diagrams/${id}.svg`),
    ].map(assetName),
  ]);
  if (config.indexable) expectedAssets.add("sitemap.xml");
  const css = [...outputs.keys()].filter((file) =>
    /^_astro\/[\w.-]+\.css$/.test(file),
  );
  assert.ok(css.length >= 1);
  assert.deepEqual(
    [...outputs.keys()].sort(),
    [...expectedPages, ...expectedAssets, ...css].sort(),
    "exact static output allowlist",
  );
  const anchors = new Map();
  const parsed = new Map();
  for (const path of expectedPages) {
    const document = [
      ...elements(parse(outputs.get(path).toString("utf8"))),
    ].map((element) => [
      element.tagName,
      Object.fromEntries(element.attrs.map(({ name, value }) => [name, value])),
    ]);
    const ids = document.flatMap(([, attr]) => (attr.id ? [attr.id] : []));
    assert.equal(ids.length, new Set(ids).size, `Duplicate ID in ${path}`);
    anchors.set(path, new Set(ids));
    parsed.set(path, document);
  }
  const metrics = {
    pages: expectedPages.size,
    total: 0,
    images: {},
    cssGzip: 0,
    javascriptGzip:
      gzip(outputs.get(assetName("site.js"))) +
      gzip(outputs.get(assetName("countdown.js"))),
    largestImage: 0,
    largestDiagram: 0,
    largestPage: 0,
    initialGzip: 0,
    internalChecks: 0,
    externalChecks: 0,
  };
  const portalImages = new Set(
    ["images/portal-admin.png", "images/portal-user.png"].map(assetName),
  );
  for (const [path, buffer] of outputs) {
    metrics.total += size(buffer);
    if (path.endsWith(".png") || /\.(?:svg|webp|jpg|avif)$/.test(path)) {
      metrics.images[path] = size(buffer);
      const group = /(?:^|\/)diagrams\//.test(path)
        ? "largestDiagram"
        : "largestImage";
      metrics[group] = Math.max(metrics[group], size(buffer));
    }
    if (path === assetName("images/share.png")) {
      assert.equal(buffer.subarray(0, 8).toString("hex"), "89504e470d0a1a0a");
      assert.equal(buffer.readUInt32BE(16), 1200);
      assert.equal(buffer.readUInt32BE(20), 630);
    }
    if (portalImages.has(path)) {
      assert.equal(buffer.subarray(0, 8).toString("hex"), "89504e470d0a1a0a");
      assert.equal(buffer.readUInt32BE(16), 1920);
      assert.equal(buffer.readUInt32BE(20), 1080);
    }
    if (path.endsWith(".png") || /\.(?:webp|jpg|avif)$/.test(path)) continue;
    const body = buffer.toString("utf8");
    assert.doesNotMatch(body, leak, `Sensitive content in ${path}`);
    assert.doesNotMatch(body, fakeClaims, `Unsupported assertion in ${path}`);
    if (config.mode === "public-prelaunch") {
      assert.doesNotMatch(
        path === "installation/index.html"
          ? body.replaceAll(
              /python3? -I -B scripts\/check-portable\.py check(?: config\/providers\.json)?(?=<\/code>)/g,
              "",
            )
          : body,
        /github\.com\/mmeshref|ghcr\.io|\/releases\/(?:tag|download)\/|dotnet (?:pack|restore|tool|run)|scripts\/(?:check-portable|doctor)|brew install|docker pull|git clone/i,
        `Private resource in ${path}`,
      );
    }
    if (path.endsWith(".svg")) {
      assert.doesNotMatch(
        body,
        /<(?:script|foreignObject)\b|\b(?:href|src)="(?:https?:|\/\/)|\bon[a-z]+=/i,
      );
    }
    if (!expectedPages.has(path)) continue;
    const document = parsed.get(path);
    const homeLinks = document.filter(
      ([tag, attrs]) =>
        tag === "a" &&
        attrs.class === "brand" &&
        attrs["aria-label"] === "Confluxor home",
    );
    assert.equal(
      homeLinks.length,
      2,
      `Missing header or footer identity in ${path}`,
    );
    const approvedSymbol =
      "M4 6H18L38 26H60V38H38L18 58H4V46H13L21 38H4V26H21L13 18H4Z";
    assert.equal(
      document.filter(
        ([tag, attrs]) => tag === "path" && attrs.d === approvedSymbol,
      ).length,
      2,
      `Incorrect production symbol in ${path}`,
    );
    assert.doesNotMatch(
      body,
      /(?:branding\/shortlist|Counterproof|Switchyard|private brand review)/i,
    );
    const indexable = config.indexable && path !== "404.html";
    const robot = document.find(
      ([tag, attrs]) => tag === "meta" && attrs.name === "robots",
    );
    assert.equal(
      robot?.[1].content,
      indexable ? "index,follow" : "noindex,nofollow,nosnippet,noarchive",
    );
    const canonical = document.filter(([, attrs]) => attrs.rel === "canonical");
    assert.equal(canonical.length, Number(indexable));
    if (indexable) {
      for (const [name, property, expected] of [
        [
          "property",
          "og:image",
          new URL(assetName("images/share.png"), config.site).href,
        ],
        [
          "name",
          "twitter:image",
          new URL(assetName("images/share.png"), config.site).href,
        ],
        [
          "property",
          "og:url",
          new URL(path.replace(/index\.html$/, ""), config.site).href,
        ],
      ]) {
        const values = document.filter(
          ([tag, attrs]) => tag === "meta" && attrs[name] === property,
        );
        assert.equal(values.length, 1, property);
        assert.equal(values[0][1].content, expected, property);
      }
      assert.equal(
        canonical[0][1].href,
        new URL(path.replace(/index\.html$/, ""), config.site).href,
      );
    } else
      assert.doesNotMatch(
        body,
        /property="og:|application\/ld\+json|name="twitter:/,
      );
    assert.equal(document.filter(([tag]) => tag === "h1").length, 1, path);
    const entryUrl = new URL(
      config.base + path.replace(/index\.html$/, ""),
      serviceOrigin,
    );
    for (const [tag, attrs] of document) {
      assert.ok(
        !Object.keys(attrs).some(
          (name) => name.startsWith("on") || name === "style",
        ),
        `Inline code in ${path}`,
      );
      assert.notEqual(tag, "style");
      assert.ok(!["iframe", "form", "embed", "object"].includes(tag));
      if (tag === "script") {
        assert.ok(
          attrs.src === config.base + assetName("site.js") ||
            (path === "index.html" &&
              attrs.src === config.base + assetName("countdown.js")) ||
            (indexable && attrs.type === "application/ld+json"),
          path,
        );
      }
      const value = attrs.href ?? attrs.src;
      if (!value || attrs.rel === "canonical") continue;
      const url = new URL(value, entryUrl);
      if (url.origin !== serviceOrigin) {
        assert.equal(tag, "a", `External resource in ${path}`);
        const allowed = new Set([
          ...(config.repository ? [config.repository] : []),
          ...config.downloads.map((item) => item.url),
        ]);
        if (config.mode === "public-release")
          allowed.add(`${config.repository}/releases/tag/${config.version}`);
        assert.ok(
          allowed.has(url.href),
          `Disallowed external link ${value} in ${path}`,
        );
        metrics.externalChecks++;
        continue;
      }
      assert.ok(url.pathname.startsWith(config.base), value);
      const relative = url.pathname.slice(config.base.length);
      const target = url.pathname.endsWith("/")
        ? relative + "index.html"
        : relative;
      assert.ok(outputs.has(target), `${path} -> ${value}`);
      if (url.hash)
        assert.ok(
          anchors.get(target)?.has(decodeURIComponent(url.hash.slice(1))),
          `${path} -> ${value}`,
        );
      metrics.internalChecks++;
    }
    metrics.largestPage = Math.max(metrics.largestPage, size(buffer));
    const initial = new Set(
      document.flatMap(([tag, attrs]) => {
        if (tag === "script" && attrs.src) return [attrs.src];
        if (tag === "link" && ["stylesheet", "icon"].includes(attrs.rel))
          return [attrs.href];
        if (tag === "img" && attrs.loading !== "lazy") return [attrs.src];
        return [];
      }),
    );
    const transfer =
      gzip(buffer) +
      [...initial].reduce(
        (sum, asset) =>
          sum + gzip(outputs.get(asset.slice(config.base.length))),
        0,
      );
    metrics.initialGzip = Math.max(metrics.initialGzip, transfer);
  }
  metrics.cssGzip = css.reduce(
    (total, file) => total + gzip(outputs.get(file)),
    0,
  );
  for (const [key, budget] of Object.entries(budgets))
    assert.ok(metrics[key] <= budget, `${key}: ${metrics[key]} > ${budget}`);
  const robots = outputs.get("robots.txt").toString("utf8");
  if (config.indexable) {
    assert.equal(
      robots,
      `User-agent: *\nAllow: /\nSitemap: ${config.site}sitemap.xml\n`,
    );
    const locations = [
      ...outputs
        .get("sitemap.xml")
        .toString("utf8")
        .matchAll(/<loc>([^<]+)<\/loc>/g),
    ].map((item) => item[1]);
    assert.deepEqual(
      locations,
      routes.map(([path]) => new URL(path, config.site).href),
    );
  } else {
    assert.equal(robots, "User-agent: *\nDisallow: /\n");
    assert.doesNotMatch(
      outputs.get("releases/index.html").toString(),
      /\/releases\/(?:tag|download)\/|Confluxor V1 is available/,
    );
  }
  return metrics;
}

if (import.meta.main) {
  const metrics = checkOutput();
  mkdirSync(".reports/prelaunch", { recursive: true });
  writeFileSync(
    ".reports/prelaunch/output.json",
    JSON.stringify({ budgets, metrics }, null, 2) + "\n",
  );
  console.log(metrics);
}
