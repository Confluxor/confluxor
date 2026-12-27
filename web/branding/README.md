# Orchestrix identity review

Open [the local comparison](index.html) in a browser. It works from the filesystem with JavaScript disabled. Each concept includes a landing-page specimen, a light and dark primary horizontal lockup, matching stacked and one-colour alternatives, a standalone symbol, an outlined wordmark, favicon and social card. Expand the file list on each specimen to inspect or save an individual asset.

**Register is the recommended proposal.** Its two broad strokes retain an open centre at favicon size. Its light and dark pairings extend the current website palette. Switchyard emphasises provider routing. Counterproof emphasises independent review. The comparison reports measured foreground/background contrast and includes 16 and 32 pixel favicon samples.

The owner selects the final identity before public publication. The qualified mark remains in the candidate site's header and metadata until that decision. Approved artwork will need to replace the deployed mark and social card together, followed by new candidate screenshots and qualification. All files in this directory are local review material and sit outside Astro's public directory.

## Asset maintenance

All three symbols and the lettering paths are drawn in this repository. Fonts used for supporting text resolve to installed system faces. There are no redistributed font files or external font requests. The artwork for which the rights holder controls the relevant rights uses the repository's Confluxor Public License 1.1 and applicable attribution. Preserve earlier valid grants and third-party rights.

To regenerate from the website directory using its existing locked tooling:

```sh
python3 branding/generate.py
node branding/render.mjs
./node_modules/.bin/prettier --write branding/index.html
node --test tests/unit/branding.test.mjs
```

The SVGs preserve vector outlines for all logo lockups. Each `social.png` is a 1200 by 630 raster export for sharing platforms that require a bitmap. The bitmap's supporting text can vary with a rendering host's installed fonts. Check the exact exported PNGs again after any regeneration.
