import assert from "node:assert/strict";
import { mkdirSync, writeFileSync } from "node:fs";
import { z } from "zod";
import { publication, validateArtifact } from "../src/config/publication.mjs";
import { getRoute, navigation, routes } from "../src/content/routes.mjs";
import {
  features,
  providers,
  dimensions,
  boundaries,
  deployments,
  workflow,
  releaseScope,
  futureDirections,
} from "../src/content/product.ts";
import { portalExperience } from "../src/content/portal.ts";
import { articles } from "../src/content/guides.ts";
import { channels, commands } from "../src/content/commands.ts";
import claims from "../src/content/claims.json" with { type: "json" };
import docs from "../src/content/docs-allowlist.json" with { type: "json" };
import artifacts from "../src/content/release-artifacts.json" with { type: "json" };

const nonempty = z.string().trim().min(1);
const slug = z.string().regex(/^(?:[a-z][a-z-]*\/)?$/);
const id = z.string().regex(/^[a-z][a-z-]*$/);
const status = z.enum(["implemented", "verification", "target", "future"]);
const claimList = z.array(z.enum(Object.keys(claims))).min(1);
const strings = z.array(nonempty).min(1);
z.record(
  nonempty,
  z.strictObject({
    status,
    sources: z
      .array(z.string().regex(/^(?:snapshot|base|owner):[a-zA-Z0-9/_.#-]+$/))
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
    claims: claimList,
  }),
)
  .min(8)
  .parse(features);
z.array(z.tuple([nonempty, nonempty]))
  .length(8)
  .parse(dimensions);
for (const rows of [
  boundaries,
  workflow,
  providers,
  releaseScope,
  futureDirections,
])
  z.array(z.tuple([nonempty, nonempty]))
    .min(1)
    .parse(rows);
z.array(z.strictObject({ id, title: nonempty, text: nonempty, items: strings }))
  .length(3)
  .parse(deployments);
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
  summary: nonempty,
  modes: z
    .array(
      z.strictObject({
        title: z.enum(["Admin", "User"]),
        description: nonempty,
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
    version: z.string().regex(/^v1\.\d+\.\d+$/),
    channel: z.enum(["archive", "native", "container"]),
    file: nonempty,
    sha256: nonempty,
    install: nonempty,
  }),
).parse(artifacts);
for (const artifact of artifacts) validateArtifact(artifact, artifact.version);
mkdirSync(".reports/prelaunch", { recursive: true });
const report = {
  pages: routes.length,
  claims: Object.keys(claims).length,
  commands: Object.keys(commands).length,
  documentationEntries: listed.length,
  publication: publication.mode,
};
writeFileSync(
  ".reports/prelaunch/content.json",
  JSON.stringify(report, null, 2) + "\n",
);
console.log(report);
