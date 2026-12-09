import approvedArtifacts from "../content/release-artifacts.json" with { type: "json" };

const repository = "https://github.com/mmeshref/orchestrix";
const modes = {
  "private-preview": [
    "Private preview",
    "Orchestrix V1 is in private development.",
  ],
  "pre-release": [
    "Pre-release",
    "Orchestrix V1 is pending public release approval.",
  ],
  "public-release": ["Public release", "Orchestrix V1 is available."],
};
const safePath = /^\/(?:[a-z0-9][a-z0-9-]*\/)*$/;
const releaseTag = /^v1\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)$/;

export function safeHttps(value) {
  let url;
  try {
    url = new URL(value);
  } catch {
    throw new Error("Expected a valid HTTPS URL.");
  }
  if (
    url.protocol !== "https:" ||
    url.username ||
    url.password ||
    /[\s\\%]/.test(value)
  )
    throw new Error("Expected HTTPS without credentials or URL escapes.");
  return url;
}

export function validateArtifact(artifact, version) {
  const { channel, file, sha256, install } = artifact;
  if (
    !["archive", "native", "container"].includes(channel) ||
    !/^[a-zA-Z0-9][a-zA-Z0-9._-]*$/.test(file) ||
    !/^[a-f0-9]{64}$/.test(sha256) ||
    typeof install !== "string" ||
    !install.trim() ||
    /[<>]/.test(install) ||
    artifact.version !== version
  )
    throw new Error("Invalid approved release artifact.");
  return {
    ...artifact,
    url: `${repository}/releases/download/${version}/${file}`,
  };
}

export function resolvePublication(env = {}, artifacts = approvedArtifacts) {
  const mode = env.ORCHESTRIX_PUBLICATION ?? "private-preview";
  if (!Object.hasOwn(modes, mode)) throw new Error("Unknown publication mode.");
  const base = env.ORCHESTRIX_BASE_PATH ?? "/";
  if (!safePath.test(base))
    throw new Error("Expected a slash-delimited ORCHESTRIX_BASE_PATH.");
  const [label, description] = modes[mode];
  const common = { mode, label, description, base, repository };
  if (mode !== "public-release") {
    return {
      ...common,
      indexable: false,
      site: "",
      version: "",
      docsVersion: "V1 preview",
      revision: "",
      downloads: [],
    };
  }

  const version = env.ORCHESTRIX_VERSION ?? "";
  const docsVersion = env.ORCHESTRIX_DOCS_VERSION ?? "";
  const revision = env.ORCHESTRIX_RELEASE_REVISION ?? "";
  if (
    !releaseTag.test(version) ||
    docsVersion !== version ||
    !/^[a-f0-9]{40}$/.test(revision) ||
    env.ORCHESTRIX_OWNER_APPROVAL !== `approved:${version}:${revision}` ||
    env.ORCHESTRIX_REPOSITORY_PUBLIC !== "confirmed"
  )
    throw new Error(
      "Public build requires the approved V1 tag and revision, matching documentation version, and confirmed public repository.",
    );
  const site = safeHttps(env.ORCHESTRIX_CANONICAL_URL);
  if (
    site.pathname !== base ||
    site.search ||
    site.hash ||
    site.port ||
    !site.hostname.includes(".") ||
    /^(?:\d+\.){3}\d+$|\.(?:example|test|invalid|local|localhost)$/.test(
      site.hostname,
    ) ||
    ["example.org", "example.com", "example.net"].includes(site.hostname)
  )
    throw new Error(
      "Canonical URL must use the approved HTTPS domain and exact website base path.",
    );
  const downloads = artifacts
    .filter((item) => item.version === version)
    .map((item) => validateArtifact(item, version));
  if (new Set(downloads.map((item) => item.file)).size !== downloads.length)
    throw new Error("Duplicate release artifact filename.");
  return {
    ...common,
    indexable: true,
    site: site.href,
    version,
    docsVersion,
    revision,
    downloads,
  };
}

export const publication = resolvePublication(process.env);
export function href(path = "") {
  return publication.base + path.replace(/^\//, "");
}
export function canonical(path = "") {
  return publication.indexable
    ? new URL(path.replace(/^\//, ""), publication.site).href
    : undefined;
}
