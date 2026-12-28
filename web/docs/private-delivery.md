# Private branch and artifact handoff

> **Historical private delivery procedure only.** This bundle and its old private remote describe the original website handoff. Do not run the following private-push procedure against the public organization repository. Use the [current contribution process](../../CONTRIBUTING.md) and separately approved website deployment/trust migration.

The delivery branch is `feature/orchestrix-website` and the prerequisite is `c4088d84b8ce9f28846b138abba3ae5d2a51d727`. The incremental bundle contains the website branch additions and requires that starting commit. The static archive is a private-preview build. Both are private delivery artifacts.

If adopting the branch from the bundle in another authorised checkout, first verify the bundle checksum against the delivery report. With the base present locally, inspect and fetch the one branch ref:

```sh
git bundle verify /path/to/orchestrix-website.bundle
git fetch /path/to/orchestrix-website.bundle refs/heads/feature/orchestrix-website:refs/heads/feature/orchestrix-website
git merge-base --is-ancestor c4088d84b8ce9f28846b138abba3ae5d2a51d727 refs/heads/feature/orchestrix-website
git diff --name-only c4088d84b8ce9f28846b138abba3ae5d2a51d727 refs/heads/feature/orchestrix-website
git ls-tree -r -z --full-tree refs/heads/feature/orchestrix-website | shasum -a 256
```

Verify that every changed path is under `web/` and that the tree and digest match the handoff. Check out the branch in the dedicated checkout and use the native verification commands in [the README](../README.md). If the branch is already present remotely, fetch it from the private repository and compare its full commit and tree.

For an authorised private push from a clean, verified checkout, confirm that the origin points to `mmeshref/orchestrix`, that GitHub reports the repository private, and that the verification workflows are disabled. Record the verification disposition and use the exact refspec:

```sh
gh repo view mmeshref/orchestrix --json nameWithOwner,isPrivate,visibility
gh workflow list --repo mmeshref/orchestrix --all
git status --porcelain=v1
git push origin refs/heads/feature/orchestrix-website:refs/heads/feature/orchestrix-website
git ls-remote --refs origin refs/heads/feature/orchestrix-website
```

A non-fast-forward push requires owner review. Bundle adoption and branch publication do not approve public release or deployment.

## Website IAM bootstrap handoff

The dedicated IAM candidate descends from the exact Refined Hybrid revision `263c2c9415fd0c988075915083f0dab992f9a9cc`. The private package in the supplied workspace is `web/.delivery/website-iam/`. Its receipt binds the candidate, source and changed-path inventory to the offline results and separate scanner reports. The bundle requires the qualified website ancestor `6687fd87755467e93aa91f1662fe0e7c5c52df90`. Start with the [owner IAM procedure](../infra/iam/README.md). The static website matches the parent build. Account credentials, actual Terraform plans and Terraform state stay outside the handoff.
