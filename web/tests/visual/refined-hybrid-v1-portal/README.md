# V1 website visual approval

The approved text-only proposal, original 22 Refined Hybrid references and 11 earlier qualified baselines remain in their historical directories. The gallery also links to the two full-resolution portal images. The new proposal uses the same 11 views in each publication mode and freezes the same clock.

From `web/` in a clean candidate on the Darwin ARM64 reference Mac, run `npm run review:native`. Open [the review gallery](index.html) and compare it with the [previously approved gallery](../refined-hybrid-v1/index.html). In addition to the gallery, inspect the roadmap and the homepage at mobile width in dark mode.

After the owner approves the exact proposal SHA-256, record it with `python3 -B scripts/visual-record.py approve --sha256 "$OWNER_APPROVED_SHA256"`. Commit only the new images, proposal and approval. Then run `bash scripts/qualify-native.sh` from the clean exact revision. The final ZIP is generated at `.reports/prelaunch/final-envelope/site.zip`.
