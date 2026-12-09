"""Render the three original identity proposals. Run from any directory with Python 3."""
from html import escape
from pathlib import Path

ROOT = Path(__file__).resolve().parent

# Hand-lettered single-line skeletons. Units are independent of installed fonts.
LETTERS = {
    "O": (18, "M15 7C15 0 2 0 2 7v9c0 8 13 8 13 0z"),
    "r": (11, "M2 21V9m0 5q2-7 8-5"),
    "c": (15, "M12 10c-3-3-10-2-10 5s7 9 11 5"),
    "h": (15, "M2 21V2m0 12c2-7 10-7 10 0v7"),
    "e": (15, "M2 15h11c0-9-11-9-11 0s8 8 11 4"),
    "s": (14, "M12 10c-5-4-11-1-10 2s10 2 10 6-7 5-11 2"),
    "t": (10, "M4 4v13q0 5 5 4M1 10h8"),
    "i": (6, "M3 10v11m0-18v1"),
    "x": (15, "M2 9l10 12m0-12L2 21"),
}
CONCEPTS = [
    dict(name="Register", slug="register", light="#F2F5EC", dark="#142B23", accent="#285741", inverse="#C2E5A7",
         font="system-ui, sans-serif", typography="System sans for headings and prose, with local monospace for measurements.",
         rationale="Two offset registration marks align around one open centre. Their opposite edges distinguish the candidate from its independent check.",
         symbol='<path fill="currentColor" d="M6 26 26 6h30v12H31L18 31v8H6zM58 38 38 58H8V46h25l13-13v-8h12z"/>',
         stroke=2.8, cap="square", spacing=1.5, heading="Engineering orchestration.", sub="Set execution limits and verify the exact candidate.", artwork="stack"),
    dict(name="Switchyard", slug="switchyard", light="#EAF1F7", dark="#13273D", accent="#22558D", inverse="#B8DDFF",
         font="ui-monospace, monospace", typography="Local monospace for headings and figures, with system sans for longer reading.",
         rationale="Three routes meet a single execution rail. Equal starting terminals give each eligible provider the same visual standing.",
         symbol='<path fill="currentColor" d="M4 6h10l18 20h26v12H27L12 21H4zM4 27h8l10 11H4zM4 48h10l6-7h15L19 59H4z"/>',
         stroke=2.4, cap="butt", spacing=2.9, heading="Choose your execution route.", sub="Review the provider, funding and authority for each work item.", artwork="route"),
    dict(name="Counterproof", slug="counterproof", light="#FBF1E8", dark="#35282A", accent="#793948", inverse="#F4C8B9",
         font="Georgia, serif", typography="Local Georgia or serif for editorial headings, with system sans for interface copy.",
         rationale="An open outer ring surrounds an independent inner seal. The small opening makes the verification boundary visible in silhouette.",
         symbol='<path fill="currentColor" d="M51 9A29 29 0 1 0 60 39H48A17 17 0 1 1 43 18z"/><path fill="currentColor" d="m27 32 7 7 23-23-7-7z"/>',
         stroke=2.1, cap="round", spacing=1.7, heading="Verify the exact candidate.", sub="Keep review decisions and verification evidence with the work.", artwork="seal"),
]

def symbol(c, x=0, y=0, scale=1, color="currentColor"):
    return f'<g transform="translate({x} {y}) scale({scale})" color="{color}">{c["symbol"]}</g>'

def word(c, x, y, scale, color):
    paths = []
    pen = 0
    for letter in "Orchestrix":
        advance, path = LETTERS[letter]
        paths.append(f'<path transform="translate({pen:.1f})" d="{path}"/>')
        if c["artwork"] == "seal" and letter in "hrti":
            paths.append(f'<path transform="translate({pen:.1f})" d="M0 21h5"/>')
        pen += advance + c["spacing"]
    return (f'<g transform="translate({x} {y}) scale({scale})" fill="none" stroke="{color}" '
            f'stroke-width="{c["stroke"]}" stroke-linejoin="round" stroke-linecap="{c["cap"]}">{"".join(paths)}</g>')

def svg(w, h, title, content):
    return (f'<svg xmlns="http://www.w3.org/2000/svg" width="{w}" height="{h}" viewBox="0 0 {w} {h}" role="img">'
            f'<title>{escape(title)}</title>{content}</svg>\n')

def bg(w, h, color):
    return f'<rect width="{w}" height="{h}" fill="{color}"/>'

def write_assets(c):
    directory = ROOT / c["slug"]
    directory.mkdir(exist_ok=True)
    def asset(name, w, h, art):
        (directory / f"{name}.svg").write_text(svg(w, h, c["name"] + " · Orchestrix " + name, art))
    asset("symbol", 64, 64, symbol(c, color=c["accent"]))
    asset("wordmark", 352, 60, word(c, 8, 3, 2.2, c["dark"]))
    asset("favicon", 64, 64, bg(64, 64, c["dark"]) + symbol(c, 3, 3, 0.9, c["inverse"]))
    for mode, paper, ink, accent in [
        ("light", c["light"], c["dark"], c["accent"]),
        ("dark", c["dark"], c["light"], c["inverse"]),
        ("mono", "none", "#151515", "#151515"),
    ]:
        asset("horizontal-" + mode, 444, 100, bg(444, 100, paper) + symbol(c, 16, 16, 1.05, accent) + word(c, 90, 21, 2.2, ink))
        asset("stacked-" + mode, 256, 170, bg(256, 170, paper) + symbol(c, 89, 13, 1.2, accent) + word(c, (256-(sum(LETTERS[l][0]+c["spacing"] for l in "Orchestrix") - c["spacing"])*1.55)/2, 106, 1.55, ink))
    art = (bg(1200, 630, c["dark"]) + symbol(c, 55, 52, 1.1, c["inverse"]) + word(c, 143, 61, 2, c["light"])
           + symbol(c, 735, 175, 6.6, c["inverse"])
           + f'<path stroke="{c["inverse"]}" d="M62 181h1074"/>'
           + f'<g font-family="sans-serif" fill="{c["light"]}"><text x="58" y="331" font-size="65">Engineering</text>'
           + '<text x="58" y="405" font-size="65">orchestration.</text><text x="62" y="550" font-size="29">Orchestrix V1.0</text></g>')
    asset("social", 1200, 630, art)

def luminance(color):
    values = [int(color[i:i+2], 16) / 255 for i in (1, 3, 5)]
    r, g, b = [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in values]
    return r * .2126 + g * .7152 + b * .0722

def contrast(a, b):
    low, high = sorted(map(luminance, (a, b)))
    return (high + .05) / (low + .05)

def review(c):
    folder = c["slug"]
    names = ["symbol","wordmark","horizontal-light","horizontal-dark","horizontal-mono","stacked-light","stacked-dark","stacked-mono","favicon","social"]
    palette = "".join(f'<li><span class="swatch" style="--swatch:{c[key]}"></span>{label} <code>{c[key]}</code></li>' for key, label in [("light","Paper"),("dark","Ink"),("accent","Accent"),("inverse","Reverse")])
    links = "".join(f'<a href="{folder}/{name}.svg">{name.replace("-", " ")}</a>' for name in names)
    return f"""
<section id="{folder}" class="concept" style="--paper:{c["light"]};--ink:{c["dark"]};--accent:{c["accent"]};--reverse:{c["inverse"]};--display:{c["font"]}">
  <header><h2>{c["name"]}</h2><p>{c["rationale"]}</p></header>
  <figure class="hero-sample" aria-label="Proposed landing-page presentation">
    <div><img class="sample-logo" src="{folder}/horizontal-light.svg" alt="Orchestrix, {c["name"]} concept"><h3>{c["heading"]}</h3><p>{c["sub"]}</p></div>
    <div class="specimen">{symbol_svg(c)}</div>
  </figure>
  <div class="details"><div><h3>Identity system</h3><p>{c["typography"]} The vector lettering is drawn for this proposal.</p>
    <ul class="palette">{palette}</ul>
    <p>Accent on paper {contrast(c['accent'], c['light']):.2f}∶1. Reverse on ink {contrast(c['inverse'], c['dark']):.2f}∶1.
    The site pairs availability labels with every state.</p></div>
    <div><h3>Lockups and favicon</h3><div class="mini"><img src="{folder}/horizontal-dark.svg" width="200" alt="Horizontal on dark">
    <img src="{folder}/stacked-mono.svg" width="88" alt="Stacked monochrome">
    <img src="{folder}/favicon.svg" width="32" height="32" alt="32 pixel favicon">
    <img src="{folder}/favicon.svg" width="16" height="16" alt="16 pixel favicon"></div><p>The primary lockup is horizontal. Use the stacked version when width is limited.</p>
    </div></div>
  <details><summary>Social image and vector files</summary><img class="social" src="{folder}/social.svg" width="600" height="315" alt="{c['name']} social-sharing concept">
    <div class="links">{links}<a href="{folder}/social.png">Social PNG</a></div></details>
</section>"""

def symbol_svg(c):
    return svg(192, 192, c["name"] + " standalone mark", symbol(c, 0, 0, 3, c["inverse"]))

for concept in CONCEPTS:
    write_assets(concept)

(ROOT / "index.html").write_text("""<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Identity review | Orchestrix</title><link rel="stylesheet" href="review.css"></head><body>
<header class="mast"><strong>Orchestrix</strong><span>Private design review</span></header>
<main><header class="intro"><h1>Three directions for Orchestrix.</h1>
<p>Compare the mark at favicon size, its one-colour silhouette and its role on a product page. All three identities are proposals awaiting owner selection.</p>
<nav aria-label="Identity concepts"><a href="#register">Register</a><a href="#switchyard">Switchyard</a><a href="#counterproof">Counterproof</a></nav></header>
<section class="recommendation"><h2>Recommended direction · Register</h2>
<p>Register preserves the qualified site’s green palette. Its two broad, flat shapes keep their separation at 16 pixels and in one colour. Switchyard makes routing explicit but has a denser junction. Counterproof makes verification explicit but its inner seal needs more space at small sizes.</p></section>
""" + "".join(review(c) for c in CONCEPTS) + "</main></body></html>\n")
