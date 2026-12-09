import { copyFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import sharp from "sharp";

const asset = (path) => fileURLToPath(new URL(path, import.meta.url));
await copyFile(asset("../brand/favicon.svg"), asset("../public/mark.svg"));
await copyFile(
  asset("../brand/social.svg"),
  asset("../public/images/share.svg"),
);
await sharp(asset("../brand/social.svg"))
  .png()
  .toFile(asset("../public/images/share.png"));

for (const size of [16, 24, 32]) {
  await sharp(asset("../brand/favicon.svg"))
    .resize(size, size)
    .png()
    .toFile(asset(`../brand/favicon-${size}.png`));
}
