// Astro hashes its CSS. Give standalone public assets equivalent cache-safe identities.
import { createHash } from "node:crypto";
import {
  readdirSync,
  readFileSync,
  mkdirSync,
  renameSync,
  writeFileSync,
} from "node:fs";
import { join, dirname, relative, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { parse, serialize } from "parse5";

function rewrite(node, targets) {
  for (const attr of node.attrs ?? []) {
    if (
      ["src", "href", "content"].includes(attr.name) &&
      targets.has(attr.value)
    ) {
      attr.value = targets.get(attr.value);
    }
  }
  for (const child of node.childNodes ?? []) rewrite(child, targets);
}

export function fingerprintOutput(directory, site) {
  const root = fileURLToPath(directory);
  const targets = new Map();
  const pages = [];
  for (const entry of readdirSync(root, {
    recursive: true,
    withFileTypes: true,
  })) {
    if (!entry.isFile()) continue;
    const file = join(entry.parentPath, entry.name);
    const path = relative(root, file).split(sep).join("/");
    if (path.endsWith(".html")) pages.push(file);
    if (!/\.(?:js|svg|png|webp|avif|jpg)$/.test(path)) continue;
    const digest = createHash("sha256")
      .update(readFileSync(file))
      .digest("hex");
    const key = `assets/${digest}/${path}`;
    mkdirSync(dirname(join(root, key)), { recursive: true });
    renameSync(file, join(root, key));
    targets.set("/" + path, "/" + key);
    targets.set(new URL(path, site).href, new URL(key, site).href);
  }
  for (const file of pages) {
    const html = parse(readFileSync(file, "utf8"));
    rewrite(html, targets);
    writeFileSync(file, serialize(html));
  }
}
