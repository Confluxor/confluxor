import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { parse } from "parse5";

const root = new URL("../../branding/", import.meta.url);
const read = (path) => readFileSync(new URL(path, root));
const review = read("index.html").toString();
function* descendants(node) {
  if (node.attrs) yield node;
  for (const child of node.childNodes ?? []) yield* descendants(child);
}
function luminance(hex) {
  const [r, g, b] = hex.match(/../g).map((octet) => {
    const value = parseInt(octet, 16) / 255;
    return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}
test("local identity review includes three distinct vector systems, social images and legible colour pairs", () => {
  const symbols = new Set();
  for (const family of ["register", "switchyard", "counterproof"]) {
    const section = [...descendants(parse(review))].find(
      (n) =>
        n.tagName === "section" &&
        n.attrs.some((a) => a.name === "id" && a.value === family),
    );
    assert.ok(section);
    const style = section.attrs.find((a) => a.name === "style").value;
    const colors = Object.fromEntries(
      [
        ...style.matchAll(/--(ink|paper|accent|reverse):\s*#([0-9a-f]{6})/gi),
      ].map((match) => [match[1], luminance(match[2])]),
    );
    for (const [a, b] of [
      ["paper", "accent"],
      ["ink", "reverse"],
      ["paper", "ink"],
    ]) {
      const [low, high] = [colors[a], colors[b]].sort((x, y) => x - y);
      assert.ok(
        (high + 0.05) / (low + 0.05) >= 4.5,
        family + " " + a + "/" + b,
      );
    }
    for (const asset of [
      "horizontal-light",
      "horizontal-dark",
      "horizontal-mono",
      "stacked-light",
      "stacked-dark",
      "stacked-mono",
      "favicon",
      "wordmark",
      "symbol",
      "social",
    ]) {
      assert.match(review, new RegExp(family + "/" + asset + "\\.svg"));
      const svg = read(family + "/" + asset + ".svg").toString();
      assert.match(svg, /<svg\b/);
      assert.doesNotMatch(
        svg,
        /<(?:script|foreignObject)\b|\s(?:href|src)=|\son[a-z]+=/i,
      );
    }
    const png = read(family + "/social.png");
    assert.deepEqual([png.readUInt32BE(16), png.readUInt32BE(20)], [1200, 630]);
    symbols.add(
      read(family + "/symbol.svg")
        .toString()
        .match(/<path[^>]* d="([^"]+)"/)[1],
    );
  }
  assert.equal(symbols.size, 3);
});
