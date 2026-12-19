"""Bakes Natural Earth data (public domain, https://www.naturalearthdata.com/) into src/Data/world.txt.

Inputs (GeoJSON from https://github.com/nvkelso/natural-earth-vector/tree/master/geojson):
  ne_110m_admin_0_countries.geojson        country outlines (1:110m)
  ne_50m_populated_places_simple.geojson   city names and positions (1:50m)

Usage: python -I tools/bake_world.py <countries.geojson> <places.geojson> <out world.txt>

Output format (UTF-8 text, one record per line, '|' separated):
  C|code|name|region|continent|labelLon|labelLat       a country (code = ADM0_A3)
  R|lon,lat lon,lat ...                                 a polygon ring of the preceding country (0.1 degree)
  T|name|code|lon|lat|population                        a city in country `code`
"""
import json
import sys


def ring_points(ring, step=0.1):
    pts = []
    for lon, lat in ring:
        p = (round(lon / step) * step, round(lat / step) * step)
        if not pts or pts[-1] != p:
            pts.append(p)
    if len(pts) > 1 and pts[0] == pts[-1]:
        pts.pop()
    return pts


def clean(s):
    return (s or "").replace("|", "/").strip()


def main(countries_path, places_path, out_path):
    countries = json.load(open(countries_path, encoding="utf-8"))
    places = json.load(open(places_path, encoding="utf-8"))
    lines = ["# Natural Earth 1:110m admin-0 countries + 1:50m populated places (public domain). Baked by tools/bake_world.py."]
    codes = set()
    for f in sorted(countries["features"], key=lambda f: f["properties"]["ADM0_A3"]):
        p = f["properties"]
        code = p["ADM0_A3"]
        if code == "ATA":
            continue  # Antarctica: no tour stops
        codes.add(code)
        lines.append("C|%s|%s|%s|%s|%.2f|%.2f" % (code, clean(p["NAME"]), clean(p["SUBREGION"]), clean(p["CONTINENT"]),
                                                 p["LABEL_X"], p["LABEL_Y"]))
        g = f["geometry"]
        polys = [g["coordinates"]] if g["type"] == "Polygon" else g["coordinates"]
        for poly in polys:
            for ring in poly:
                pts = ring_points(ring)
                if len(pts) >= 3:
                    lines.append("R|" + " ".join("%g,%g" % (round(x, 1), round(y, 1)) for x, y in pts))
    seen = set()
    for f in sorted(places["features"], key=lambda f: (-(f["properties"].get("pop_max") or 0), f["properties"]["name"])):
        p = f["properties"]
        code = p.get("adm0_a3")
        name = clean(p.get("nameascii") or p.get("name"))
        if code not in codes or not name or (code, name) in seen:
            continue
        seen.add((code, name))
        lines.append("T|%s|%s|%.2f|%.2f|%d" % (name, code, p["longitude"], p["latitude"], p.get("pop_max") or 0))
    with open(out_path, "w", encoding="utf-8", newline="\n") as fh:
        fh.write("\n".join(lines) + "\n")
    print("countries", len(codes), "cities", len(seen), "lines", len(lines))


if __name__ == "__main__":
    main(*sys.argv[1:4])
