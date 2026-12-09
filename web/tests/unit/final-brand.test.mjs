import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import sharp from "sharp";

const read = (path) => readFileSync(new URL(`../../${path}`, import.meta.url));
const approvedPath =
  "M4 6H18L38 26H60V38H38L18 58H4V46H13L21 38H4V26H21L13 18H4Z";

test("final lockups preserve the approved three inlets, lettering and proportions", () => {
  for (const variant of ["horizontal", "stacked"]) {
    for (const tone of ["light", "dark", "mono"]) {
      const name = `${variant}-${tone}.svg`;
      const drawing = read(`brand/${name}`).toString();
      assert.ok(drawing.includes(approvedPath));
      const reference = read(`branding/register/${name}`).toString();
      const split = (svg) => svg.indexOf("</g>") + "</g>".length;
      const symbol = (svg) =>
        svg.slice(0, split(svg)).replace(/<title>.*?<\/title>/, "");
      assert.equal(
        symbol(drawing),
        symbol(reference.replace(/d="[^"]+"/, `d="${approvedPath}"`)),
      );
      assert.match(drawing, /<title>Confluxor /);
      const glyphs = (svg) =>
        [...svg.matchAll(/<path transform="translate[^"]+" d="([^"]+)"/g)].map(
          (match) => match[1],
        );
      assert.equal(glyphs(drawing).length, "Confluxor".length);
      assert.deepEqual(
        glyphs(drawing),
        glyphs(read("brand/wordmark.svg").toString()),
      );
    }
  }
  assert.ok(read("brand/primary.svg").toString().includes(approvedPath));
});

test("favicon keeps three separate inlets and one outlet at all supported raster sizes", async () => {
  for (const size of [16, 24, 32]) {
    const fromVector = await sharp(read("public/mark.svg"))
      .resize(size, size)
      .removeAlpha()
      .raw()
      .toBuffer();
    const raster = await sharp(read(`brand/favicon-${size}.png`))
      .removeAlpha()
      .raw()
      .toBuffer();
    assert.deepEqual(fromVector, raster);
    function countBands(x) {
      let bands = 0;
      let previous = false;
      for (let y = 0; y < size; y++) {
        const inside = raster[(y * size + x) * 3] > 140;
        if (inside && !previous) bands++;
        previous = inside;
      }
      return bands;
    }
    assert.equal(countBands(Math.floor(size * 0.17)), 3);
    assert.equal(countBands(Math.floor(size * 0.8)), 1);
  }
});

test("deployed favicon and social artwork match approved original vector sources", async () => {
  for (const [source, deployed] of [
    ["favicon.svg", "mark.svg"],
    ["social.svg", "images/share.svg"],
  ]) {
    assert.deepEqual(read(`brand/${source}`), read(`public/${deployed}`));
    assert.ok(read(`brand/${source}`).toString().includes(approvedPath));
  }
  // Sample the large symbol only. Captions use the local system typeface.
  const box = { left: 740, top: 180, width: 380, height: 380 };
  const pixels = (source) =>
    sharp(source).extract(box).removeAlpha().raw().toBuffer();
  assert.deepEqual(
    await pixels(read("brand/social.svg")),
    await pixels(read("public/images/share.png")),
  );
});

test("production light and dark text combinations meet normal-text contrast", () => {
  const css = read("src/styles/site.css").toString();
  const schemes = [
    ":root",
    ':root[data-theme="dark"]',
    ":root:not([data-theme])",
  ];
  function luminance(hex) {
    if (hex.length === 3) hex = [...hex].map((digit) => digit + digit).join("");
    const [r, g, b] = hex.match(/../g).map((channel) => {
      const value = Number.parseInt(channel, 16) / 255;
      return value <= 0.04045
        ? value / 12.92
        : ((value + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  }
  for (const scheme of schemes) {
    const declarations = css.split(scheme + " {")[1].split("}")[0];
    const tokens = Object.fromEntries(
      [...declarations.matchAll(/--([\w-]+):\s*#([\da-f]+);/gi)].map(
        ([, name, hex]) => [name, luminance(hex)],
      ),
    );
    function verify(foreground, background) {
      const [high, low] = [tokens[foreground], tokens[background]].sort(
        (a, b) => b - a,
      );
      assert.ok(
        (high + 0.05) / (low + 0.05) >= 4.5,
        `${scheme} ${foreground} on ${background}`,
      );
    }
    for (const background of ["paper", "surface", "mint"]) {
      for (const foreground of ["ink", "accent", "muted", "warn"])
        verify(foreground, background);
    }
    verify("on-solid", "solid");
  }
});
