# Offline distribution inventories

The V10 inventory generator produces `confluxor-sbom-v1` and
`confluxor-cbom-v1` JSON review records. They are private candidate
evidence. An inventory is scoped to the exact source and artifact manifest
identities it records. This schema is local to Confluxor.

Use an approved persistent engineering root populated with the exact source
repository, distribution build payloads, sealed native packages, the independent extraction readback,
and the corresponding local NuGet cache. The generator reads Git objects and local
files, with no service or package registry calls.

```sh
python3 -I -B scripts/release/inventory.py generate \
  --source "$CANDIDATE_SOURCE" --revision "$CANDIDATE_COMMIT" \
  --payload "$VERIFIED_BUILD_PAYLOAD" --sealed "$SEALED_PACKAGE_DIRECTORY" \
  --package-readback "$INDEPENDENT_PACKAGE_READBACK" \
  --nuget-cache "$RESOLVED_NUGET_CACHE" --output "$PRIVATE_INVENTORY_DIRECTORY"
```

Use `verify` with the same arguments to rebuild the records and compare
every byte. The output directory must be a new private location for
generation. For verification it needs the previously retained files.
`CONFLUXOR_ENGINEERING_CUSTODY` identifies the approved owner-private root.
The current profile expects the macOS ARM64 and Linux ARM64 CLI and runtime
packages. Generate a separate record for a different artifact set.

The SBOM records the sealed native manifests and producer file digests,
actual .NET entry-point dependency graphs, dependency edges and local license
evidence. The extraction readback ties each packaged file count to its
sealed hash. The packaged notice graph records host and runtime inputs
declared in the staging inventory, including apphost components outside
the managed dependency graphs. When the build used an SDK apphost template,
the inventory records its exact producer-reported template hash separately.
This does not establish that SDK host notices are complete. Portable archive members are compared
against their staged payload without extraction. The framework-dependent
CLI tool's manifest, resolved libraries and member digests are recorded
separately. A signed NuGet full archive digest can differ from its restore
content hash. Both are recorded with distinct provenance. The JavaScript
lock graphs record runtime, optional, peer and build/test inputs. The complete
lock graph does not establish which bytes survived the portal bundler.
Third-party notices, system dependencies and external tools require separate
scope review. A vendor license file is a review input and does not establish
that the artifact carries all required upstream notices.

The CBOM ties the current [cryptographic inventory](../architecture/cryptographic-inventory.md)
to the candidate and lists source anchors by reviewed boundary. Source
anchors do not establish deployed cipher suites, trust state, peer behavior,
or custody of keys. Supply deployment-specific evidence for those claims.
Review both inventories independently before a release-readiness disposition.
Regenerate when the source revision, artifact, restored graph, or applicable
configuration changes.
