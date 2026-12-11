import approvedArtifacts from "../content/release-artifacts.json" with { type: "json" };

const productionOrigin = "https://confluxor.io";
const repository = "https://github.com/mmeshref/confluxor";
const modes = {
  "private-preview": [
    "Private preview",
    "Confluxor V1 is in private development.",
  ],
  "pre-release": [
    "Pre-release",
    "Confluxor V1 is pending public release approval.",
  ],
  "public-prelaunch": [
    "Public pre-launch",
    "Explore Confluxor V1.0 before launch. Public product availability requires a separate release approval.",
  ],
  "public-release": ["Public release", "Confluxor V1 is available."],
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
  if (mode === "public-prelaunch") {
    if (
      base !== "/" ||
      (env.ORCHESTRIX_CANONICAL_URL &&
        safeHttps(env.ORCHESTRIX_CANONICAL_URL).href !== productionOrigin + "/")
    )
      throw new Error(
        "Public pre-launch requires the canonical apex domain at its root.",
      );
    return {
      ...common,
      repository: "",
      indexable: true,
      site: productionOrigin + "/",
      version: "",
      docsVersion: "Pre-launch guides",
      revision: "",
      downloads: [],
    };
  }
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
    env.ORCHESTRIX_V11_REVISION !== revision ||
    env.ORCHESTRIX_REPOSITORY_PUBLIC !== "confirmed"
  )
    throw new Error(
      "Public build requires the approved V1 tag and revision, matching independent assurance revision, matching documentation version, and confirmed public repository.",
    );
  const site = safeHttps(env.ORCHESTRIX_CANONICAL_URL);
  if (
    site.origin !== productionOrigin ||
    site.pathname !== base ||
    site.search ||
    site.hash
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
