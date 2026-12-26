#!/usr/bin/env python3
"""Draws every line that rail-routes has found over all tracks, one panel for each journey, to check by eye. Usage: rail-picture.py OUT.html [WORD-IN-THE-LIST-OF-PLACES]"""
import html, json, math, sqlite3, sys

W, H, EDGE = 900, 620, 30
db = sqlite3.connect("file:data/rail-routes.db?mode=ro", uri=True)
word = sys.argv[2] if len(sys.argv) > 2 else ""
ways = [(p, i, json.loads(s), json.loads(c), g) for p, i, s, c, g in db.execute("select places, id, shape, stops, ignored from ways where id is not null order by places") if word in p]
tracks = [[(p["lat"], p["lon"]) for p in e["geometry"]] for e in json.load(open("data/rail-tracks.json"))["elements"] if e["type"] == "way"]
boxes = [(min(a for a, _ in t), min(o for _, o in t), max(a for a, _ in t), max(o for _, o in t)) for t in tracks]

def panel(places, ident, shape, stops, ignored):
    line = [(p["Lat"], p["Lon"]) for p in shape]
    south, north, west, east = min(a for a, _ in line), max(a for a, _ in line), min(o for _, o in line), max(o for _, o in line)
    squeeze = math.cos(math.radians((south + north) / 2))
    scale = min((W - 2 * EDGE) / max((east - west) * squeeze, 1e-6), (H - 2 * EDGE) / max(north - south, 1e-6))
    xy = lambda p: ((p[1] - (west + east) / 2) * squeeze * scale + W / 2, H / 2 - (p[0] - (south + north) / 2) * scale)
    path = lambda pts: "M" + "L".join("%.1f %.1f" % xy(p) for p in pts)
    out = [f'<svg viewBox="0 0 {W} {H}" width="{W}" height="{H}"><rect width="100%" height="100%" fill="#f4f6f7"/>']
    grey = [t for t, (s, w, n, e) in zip(tracks, boxes) if n >= south - .02 and s <= north + .02 and e >= west - .03 and w <= east + .03]
    out.append(f'<path d="{"".join(path(t) for t in grey)}" fill="none" stroke="#9aa5ad" stroke-width="1"/>')
    out.append(f'<path d="{path(line)}" fill="none" stroke="#d1005d" stroke-width="3" stroke-opacity=".75" stroke-linejoin="round"/>')
    along, at = [0.0], 0
    for a, b in zip(line, line[1:]):
        along.append(along[-1] + math.hypot((a[0] - b[0]) * 111195, (a[1] - b[1]) * 111195 * math.cos(math.radians((a[0] + b[0]) / 2))))
    for n, stop in enumerate(stops):
        while at < len(along) - 1 and along[at] < stop["DistanceM"] - 1: at += 1
        x, y = xy(line[at])
        out.append(f'<circle cx="{x:.1f}" cy="{y:.1f}" r="4" fill="#fff" stroke="#111" stroke-width="1.5"/><text x="{x + 7:.1f}" y="{y + (-6 if n % 2 else 13):.1f}" font-size="12">{html.escape(stop["StopId"])}</text>')
    title = f"{along[-1] / 1000:.1f} km, {ident}: {places}" + (f" (ignored: {ignored})" if ignored else "")
    return f"<figure><figcaption>{html.escape(title)}</figcaption>{''.join(out)}</svg></figure>"

with open(sys.argv[1], "w") as page:
    page.write('<!doctype html><meta charset="utf-8"><title>Rail ways</title><style>body{font:13px sans-serif;margin:8px;display:grid;grid-template-columns:repeat(2,900px);gap:8px}figure{margin:0}figcaption{height:2.6em;overflow:hidden}text{paint-order:stroke;stroke:#fff;stroke-width:3px}</style>')
    page.write("".join(panel(*w) for w in ways))
print(f"{len(ways)} journeys in {sys.argv[1]}")
