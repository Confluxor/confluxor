"""Serve four private branding studies of the same verified pre-launch artifact."""
import argparse
from functools import partial
from html import escape
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import re
import shutil
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / "deployment"))
from artifact import inspect

BASE = "8be7c9cdffbebc8e4314af9b6fa8d2dbf79732ce"
DIGEST = "22502cd46eac5768e6ed6ac1be3c35745e88c63683e9636cd74f41a2b6e4b2cc"
TITLES = {
    "register": ("Original Register", "Two offset corners align around an open centre."),
    "switchyard": ("Original Switchyard", "Three separate routes converge on one execution rail."),
    "palette": ("Switchyard in forest green", "Original routing geometry with Register’s palette, wordmark and sans-serif headings."),
    "hybrid": ("Refined hybrid", "Three equal inlets share one trunk. Open notches and a centred output keep each route visible at 16 px."),
}
GREEN = ("#F2F5EC", "#142B23", "#285741", "#C2E5A7")
BLUE = ("#EAF1F7", "#13273D", "#22558D", "#B8DDFF")
# The two eight-unit openings remain two pixels wide in a 16px unpadded mark.
HYBRID = "M4 6H18L38 26H60V38H38L18 58H4V46H13L21 38H4V26H21L13 18H4Z"


def geometry(name):
    svg = (HERE.parent / name / "symbol.svg").read_text()
    return re.search(r'<path fill="currentColor" d="([^"]+)"', svg)[1]


def art(slug, filename):
    original = slug if slug in ("register", "switchyard") else "register"
    raw = (HERE.parent / original / (filename + ".svg")).read_text()
    if slug in ("palette", "hybrid"):
        path = geometry("switchyard") if slug == "palette" else HYBRID
        raw = raw.replace(geometry("register"), path).replace("Register ·", TITLES[slug][0] + " ·")
    return raw


def theme(slug):
    paper, ink, accent, inverse = BLUE if slug == "switchyard" else GREEN
    heading = "var(--mono)" if slug == "switchyard" else "var(--sans)"
    light = f"--paper:{paper};--ink:{ink};--accent:{accent};--solid:{accent};--deep:{ink};--snow:{paper};--surface:color-mix(in srgb,{paper},white 60%);--mint:color-mix(in srgb,{inverse},{paper} 60%);"
    dark = f"--paper:{ink};--surface:color-mix(in srgb,{ink},black 12%);--ink:{paper};--accent:{inverse};--solid:{inverse};--on-solid:{ink};--mint:color-mix(in srgb,{ink},{accent} 35%);"
    return f""":root{{{light}--sans:system-ui,sans-serif;--mono:ui-monospace,SFMono-Regular,Consolas,monospace}}
:root[data-theme=dark]{{{dark}}}
@media(prefers-color-scheme:dark){{:root:not([data-theme]){{{dark}}}}}
h1,h2,h3{{font-family:{heading}}}
code,pre,.mono,.launch-digits dd,time{{font-family:var(--mono);font-variant-numeric:tabular-nums}}
.brand{{color:var(--accent)}}.brand svg{{height:32px;width:auto;max-width:150px}}
"""


def render(root, archive):
    _, files = inspect(archive.read_bytes(), DIGEST, BASE)
    timer = next(path for path in files if path.endswith("/countdown.js"))
    timer_markup = re.search(r'<section class="launch-panel".*?</section>', files["index.html"].decode())[0]
    cards = []
    for slug, (title, description) in TITLES.items():
        folder = root / slug
        folder.mkdir()
        for name in ("horizontal-light", "horizontal-dark", "horizontal-mono", "favicon", "symbol"):
            (folder / (name + ".svg")).write_text(art(slug, name))
        (folder / "identity.css").write_text(theme(slug))
        # Transparent lockup inherits scheme colour in the real site header and footer.
        lockup = art(slug, "horizontal-mono").replace("#151515", "currentColor")
        for name, data in files.items():
            dst = folder / name
            dst.parent.mkdir(parents=True, exist_ok=True)
            if name.endswith(".html"):
                html = data.decode()
                html = re.sub(r'<img [^>]*?/mark\.svg"[^>]*>\s*Orchestrix', lambda _: lockup, html)
                html = re.sub(r'(<link rel="icon" href=")[^"]+', r'\g<1>/favicon.svg', html)
                html = re.sub(r'(href|src)="/(?!/)', rf'\1="/{slug}/', html)
                html = html.replace("</head>", f'<link rel="stylesheet" href="/{slug}/identity.css"></head>')
                data = html.encode()
            dst.write_bytes(data)
        paper, ink, accent, inverse = BLUE if slug == "switchyard" else GREEN
        sizes = "".join(f'<figure><img src="{slug}/favicon.svg" width="{size}" height="{size}" alt=""><figcaption>{size} px</figcaption></figure>' for size in (16, 24, 32))
        colors = "".join(f'<li><i style="background:{v}"></i>{v}</li>' for v in (paper, ink, accent, inverse))
        clock = re.sub(r'<script .*?</script>', '', timer_markup)
        clock = re.sub(r'((?:id|aria-labelledby|aria-controls)=")(launch-(?:heading|digits))"', rf'\1\2-{slug}"', clock)
        heading = "var(--mono)" if slug == "switchyard" else "system-ui,sans-serif"
        cards.append(f"""<article style="--paper:{paper};--ink:{ink};--accent:{accent};--reverse:{inverse};--heading:{heading}">
<header><h2>{escape(title)}</h2><p>{description}</p></header>
<div class="mark"><img src="{slug}/symbol.svg" alt="{title} standalone symbol"></div>
<div class="lockups"><img src="{slug}/horizontal-light.svg" alt="Horizontal logo on light"><img src="{slug}/horizontal-dark.svg" alt="Horizontal logo on dark"><img src="{slug}/horizontal-mono.svg" alt="Monochrome horizontal logo"></div>
<section class="favicon"><h3>Favicon</h3><div>{sizes}</div></section><ul class="swatches" aria-label="Colour palette">{colors}</ul>
<div class="sample"><h3>Engineering orchestration.</h3><p>Route work across providers, set execution and spending limits, and verify each candidate before an engineer approves it.</p>
{clock}<a href="{slug}/">Open landing page ↗</a></div>
<nav aria-label="{title} documentation"><h3>Documentation</h3><a href="{slug}/docs/">Overview</a><a href="{slug}/architecture/">Architecture</a><a href="{slug}/configuration/">Configuration</a><a href="{slug}/cli/">CLI</a></nav></article>""")
    shutil.copyfile(HERE / "review.css", root / "review.css")
    (root / "index.html").write_text(f"""<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Orchestrix — identity shortlist</title><link rel="stylesheet" href="/review.css">
<header class="mast"><strong>Orchestrix</strong><span>Private brand review</span></header>
<main><h1>Identity shortlist</h1><p class="intro">Compare the original marks with two forest-green variations. Each landing page opens the same pre-launch site with the proposed identity.</p><div class="grid">{''.join(cards)}</div></main>
<script type="module" src="/register/{timer}"></script></html>""")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path, help="Delivered 8be7c9c site.zip")
    parser.add_argument("--port", type=int, default=4193)
    args = parser.parse_args()
    with TemporaryDirectory(prefix="orchestrix-brand-review-") as work:
        render(Path(work), args.archive)
        handler = partial(SimpleHTTPRequestHandler, directory=work)
        with ThreadingHTTPServer(("127.0.0.1", args.port), handler) as server:
            print(f"Private shortlist: http://127.0.0.1:{args.port}/", flush=True)
            server.serve_forever()
