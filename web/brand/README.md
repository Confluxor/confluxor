# Confluxor visual identity

Refined Hybrid is the owner-approved production identity. The three inlets converge on a single output. Keep the notches open, the output centred and the outlined wordmark at its supplied proportion.

| Use                                    | Master                                                                                                  |
| -------------------------------------- | ------------------------------------------------------------------------------------------------------- |
| Website header, footer and error pages | `primary.svg`, transparent horizontal lockup inheriting the surrounding accent                          |
| Light or dark presentation             | `horizontal-light.svg`, `horizontal-dark.svg`, `stacked-light.svg`, `stacked-dark.svg`                  |
| One-colour reproduction                | `horizontal-mono.svg`, `stacked-mono.svg`, `symbol-mono.svg`                                            |
| Standalone path or lettering           | `symbol.svg` for light surfaces, `symbol-dark.svg` for dark surfaces, `wordmark.svg`                    |
| Browser icon                           | `favicon.svg` with the green symbol on a forest field. The PNGs show 16, 24 and 32 pixel reproductions. |
| Social sharing                         | `social.svg` at 1200 × 630 and the published raster in `../public/images/share.png`                     |

Preserve the view box and built-in spacing. Render the horizontal lockup at 32 pixels high in desktop navigation and 27 pixels on narrow screens. Use the standalone mark when there is insufficient room for legible lettering. Use one solid colour for the complete symbol. An interactive logo needs an accessible name describing its destination.

## Colour and type

| Token         | Value                                               | Use                                                     |
| ------------- | --------------------------------------------------- | ------------------------------------------------------- |
| Ivory         | `#F2F5EC`                                           | Light canvas, dark-theme text                           |
| Forest        | `#142B23`                                           | Primary ink, dark canvas                                |
| Forest accent | `#285741`                                           | Light-theme logo, links and buttons                     |
| Light green   | `#C2E5A7`                                           | Dark-theme logo, links and highlights                   |
| Editorial     | `system-ui, sans-serif`                             | Marketing headings, navigation, body copy               |
| Technical     | `ui-monospace, SFMono-Regular, Consolas, monospace` | Code, metrics, identifiers and tabular countdown digits |

The theme mappings and accessible focus colours are in `src/styles/site.css`. Pair forest ink with ivory, forest accent with ivory, and light green with forest. Give each availability and verification status a text label. All typography resolves locally.

## Production assets

From `web/`, run `node scripts/render-brand.mjs` with the locked dependencies installed. The shared Astro layout embeds the primary vector and references the favicon and sharing graphic. Public pre-launch builds fingerprint those resources. Earlier review materials remain in the private `branding/` directory. Publish only the validated static deployment archive.
