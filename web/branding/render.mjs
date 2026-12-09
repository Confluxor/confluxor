import { fileURLToPath } from "node:url";
import sharp from "sharp";

// Astro's existing locked image processor rasterises only the review social cards.
for (const concept of ["register", "switchyard", "counterproof"]) {
  const path = fileURLToPath(
    new URL(`./${concept}/social.svg`, import.meta.url),
  );
  await sharp(path)
    .png()
    .toFile(path.replace(/\.svg$/, ".png"));
}
