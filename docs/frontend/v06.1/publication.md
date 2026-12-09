# Adopt the exact V06.1 checkpoint and publish the dedicated branch

The approved product checkpoint is `2e747525b7b4f45e4e1a2d73ad8a4699477485c3` with Git tree `d005525459388fb043a863682012d961281cc29f`. It descends directly from `7147a5350d130d268366f1c48bc1b2ce024b3d5e`. The verification handoff is a frontend-only descendant of the approved checkpoint. Obtain the expected bundle SHA-256, target commit and tree from the corresponding delivery manifest.

Use a clean checkout of `feature/v06-1-production-frontend` in the private Orchestrix repository. If the checkout starts at `7147a535…`, import the unified product bundle first. If it already contains the exact product checkpoint, import the verification bundle directly. For each import:

```sh
branch=feature/v06-1-production-frontend
test "$(git branch --show-current)" = "$branch" &&
test -z "$(git status --porcelain)" &&
test "$(shasum -a 256 "$bundle" | awk '{ print $1 }')" = "$bundle_sha256" &&
git bundle verify "$bundle" &&
git fetch --no-tags "$bundle" "refs/heads/$branch" &&
test "$(git rev-parse FETCH_HEAD)" = "$candidate" &&
test "$(git rev-parse "$candidate^{tree}")" = "$candidate_tree" &&
git merge --ff-only "$candidate"
```

For custody, regenerate the binary-safe, NUL-delimited canonical tree manifest with:

```sh
git ls-tree -rz "$candidate" > canonical-tree.manifest
shasum -a 256 canonical-tree.manifest
```

Confirm the product checkpoint is an ancestor of the verification commit with `git merge-base --is-ancestor 2e747525b7b4f45e4e1a2d73ad8a4699477485c3 "$candidate"`. Compare frontend-only file scope and run the [owner-native verifier](verification.md). The approved product archive has SHA-256 `4b751c35c0223956d01e3b0f0268a4a5bfdcd4e75fad194ed353e6ae63509053`.

Before pushing, verify that `origin` is the private Orchestrix repository and both tracked workflows `offline-regression.yml` and `test-integrity.yml` are disabled in GitHub. For example, run `gh repo view --json nameWithOwner,isPrivate` and `gh api "repos/$repo/actions/workflows/$workflow" --jq .state` for each workflow using the verified repository name. Inspect the dedicated branch using `git ls-remote --exit-code --heads origin "refs/heads/$branch"`. If it exists, fetch only that ref and require its fetched tip to be an ancestor of the candidate. Exit 2 with no ref means the branch is absent. Resolve any other failure before publishing.

```sh
git push origin "$candidate:refs/heads/feature/v06-1-production-frontend"
git ls-remote --heads origin refs/heads/feature/v06-1-production-frontend
```

The push uses Git's normal fast-forward protection. Compare the returned remote tip to the exact candidate. Keep this dedicated branch and the active V06 branch for later reconciliation.
