# Import and publish the private frontend candidate

The continuation is packaged as a thin Git bundle rooted at the delivered frontend commit `7147a5350d130d268366f1c48bc1b2ce024b3d5e`. Its manifest identifies the final candidate commit, Git tree, bundle SHA-256, and the canonical full tree manifest. Verify those values before importing. Work from the clean, dedicated `feature/v06-1-production-frontend` checkout at the starting commit.

```sh
branch=feature/v06-1-production-frontend
base=7147a5350d130d268366f1c48bc1b2ce024b3d5e
test "$(git branch --show-current)" = "$branch" &&
test "$(git rev-parse HEAD)" = "$base" &&
test -z "$(git status --porcelain)" &&
git bundle verify "$bundle" &&
git fetch --no-tags "$bundle" "refs/heads/$branch" &&
test "$(git rev-parse FETCH_HEAD)" = "$candidate" &&
test "$(git rev-parse "$candidate^{tree}")" = "$candidate_tree" &&
git merge --ff-only "$candidate"
```

Set `bundle`, `candidate` and `candidate_tree` to the delivery manifest values. Inspect the frontend-only list from `git diff --name-only "$base" "$candidate"`, run development integrity, and run the [owner-native procedure](verification.md) on that revision. Keep native verification evidence local until reviewed.

Before publication, confirm the origin is the private Orchestrix repository, the tracked verification workflows remain disabled, and the dedicated remote branch is an ancestor of the candidate. Check the current hosting records for both tracked workflows. With those checks satisfied, use `git push origin "$candidate:refs/heads/$branch"`. Verify the resulting remote ref against the exact candidate. Retain this frontend branch and the concurrent backend branch. Shared backend integration, public exposure and release have separate approval gates.
