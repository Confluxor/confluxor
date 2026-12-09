import assert from "node:assert/strict";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { z } from "zod";
import { publication, validateArtifact } from "../src/config/publication.mjs";
import { getRoute, navigation, routes } from "../src/content/routes.mjs";
import {
  evidence,
  features,
  providers,
  platforms,
  dimensions,
  boundaries,
  deployments,
  workflow,
  milestones,
} from "../src/content/product.ts";
import { portalExperience } from "../src/content/portal.ts";
import { articles } from "../src/content/guides.ts";
import { channels, commands } from "../src/content/commands.ts";
import claims from "../src/content/claims.json" with { type: "json" };
import screenshots from "../src/content/screenshots.json" with { type: "json" };
import docs from "../src/content/docs-allowlist.json" with { type: "json" };
import artifacts from "../src/content/release-artifacts.json" with { type: "json" };

const nonempty = z.string().trim().min(1);
const slug = z.string().regex(/^(?:[a-z][a-z-]*\/)?$/);
const id = z.string().regex(/^[a-z][a-z-]*$/);
const status = z.enum(["implemented", "verification", "target", "future"]);
const claimList = z.array(z.enum(Object.keys(claims))).min(1);
const strings = z.array(nonempty).min(1);
assert.equal(Object.keys(evidence).length, 4);
z.record(
  nonempty,
  z.strictObject({
    status,
    sources: z
      .array(
        z
          .string()
          .regex(/^(?:snapshot|base|owner|integrated):[a-zA-Z0-9/_.#-]+$/),
      )
      .min(1),
    scope: nonempty,
  }),
).parse(claims);
z.array(
  z.strictObject({
    id,
    title: nonempty,
    summary: nonempty,
    points: strings,
    status,
    claims: claimList,
  }),
)
  .min(8)
  .parse(features);
z.array(z.tuple([nonempty, nonempty, status]))
  .min(1)
  .parse(providers);
z.array(z.tuple([nonempty, nonempty, nonempty]))
  .min(1)
  .parse(platforms);
z.array(z.tuple([nonempty, nonempty]))
  .length(8)
  .parse(dimensions);
for (const rows of [boundaries, workflow])
  z.array(z.tuple([nonempty, nonempty]))
    .min(1)
    .parse(rows);
z.array(z.strictObject({ id, title: nonempty, text: nonempty, items: strings }))
  .length(3)
  .parse(deployments);
z.array(z.tuple([z.string().regex(/^V\d{2}(?:\.\d)?$/), nonempty, nonempty]))
  .min(7)
  .parse(milestones);
z.record(
  nonempty,
  z
    .array(
      z.strictObject({
        title: nonempty,
        paragraphs: strings,
        claims: claimList,
        links: z.array(z.tuple([nonempty, nonempty])).optional(),
      }),
    )
    .min(1),
).parse(articles);
z.strictObject({
  status: nonempty,
  summary: nonempty,
  modes: z
    .array(
      z.strictObject({
        title: z.enum(["Admin", "User"]),
        mapped: nonempty,
        pending: nonempty,
        claims: claimList,
      }),
    )
    .length(2),
  identity: strings,
}).parse(portalExperience);
z.array(z.tuple([slug, nonempty, nonempty])).parse(routes);
z.array(z.strictObject({ label: nonempty, routes: z.array(slug).min(1) }))
  .min(1)
  .parse(docs);
const listed = docs.flatMap((group) => group.routes);
assert.deepEqual(
  [...listed].sort(),
  routes
    .map(([path]) => path)
    .filter((path) => path && path !== "docs/")
    .sort(),
);
for (const path of navigation) getRoute(path);

const approvedCommands = z
  .record(
    nonempty,
    z.strictObject({
      title: nonempty,
      code: nonempty,
      claim: z.enum(["source", "cli"]),
      where: nonempty,
    }),
  )
  .parse(commands);
for (const command of Object.values(approvedCommands)) {
  assert.ok(
    claims[command.claim].sources.some((source) => source.startsWith("base:")),
  );
  assert.doesNotMatch(
    command.code,
    /(?:curl|wget)\b|\/Users\/|\/home\/|\/private\/|--token[ =]|https?:\/\//,
  );
}
z.array(
  z.strictObject({
    id,
    label: nonempty,
    title: nonempty,
    description: nonempty,
  }),
)
  .length(4)
  .parse(channels);
z.array(
  z.strictObject({
    id,
    pages: z.array(slug).min(1),
    title: nonempty,
    caption: nonempty,
    alt: nonempty,
    width: z.number().int().positive(),
    height: z.number().int().positive(),
    asset: z.string().regex(/^images\/[a-z0-9-]+\.(?:svg|avif|webp|png|jpg)$/),
    source: nonempty,
    approval: z.enum(["concept", "approved"]),
    replacement: nonempty,
  }),
)
  .min(2)
  .parse(screenshots);
assert.equal(
  new Set(screenshots.map((item) => item.id)).size,
  screenshots.length,
);
for (const item of screenshots) {
  assert.ok(existsSync("public/" + item.asset), item.asset);
  for (const page of item.pages) getRoute(page);
  if (item.approval === "concept") {
    assert.match(item.asset, /\.svg$/);
    assert.match(item.alt, /^Conceptual /);
    assert.ok(
      readFileSync("public/" + item.asset, "utf8").includes(
        `width="${item.width}" height="${item.height}"`,
      ),
    );
  } else {
    assert.doesNotMatch(item.asset, /\.svg$/);
    assert.doesNotMatch(item.source, /concept/i);
  }
}
z.array(
  z.strictObject({
    version: z.string().regex(/^v1\.\d+\.\d+$/),
    channel: z.enum(["archive", "native", "container"]),
    file: nonempty,
    sha256: nonempty,
    install: nonempty,
  }),
).parse(artifacts);
for (const artifact of artifacts) validateArtifact(artifact, artifact.version);
mkdirSync(".reports", { recursive: true });
const report = {
  pages: routes.length,
  claims: Object.keys(claims).length,
  commands: Object.keys(commands).length,
  screenshots: screenshots.length,
  documentationEntries: listed.length,
  publication: publication.mode,
};
writeFileSync(".reports/content.json", JSON.stringify(report, null, 2) + "\n");
console.log(report);
