"""Geokoda places.csv mot OpenStreetMap Nominatim (fallback tills Ortnamn-vektor är på plats).

Läser data/places.csv, skriver INTE över den utan skapar data/geocode-candidates.csv
med förslag som granskas manuellt innan lat/lon kopieras in i places.csv/events.

Respekterar Nominatims policy: max 1 anrop/sekund, egen User-Agent krävs.
Kör: python3 tools/geocode_nominatim.py  (ev. --limit 10 för test)

Nästa steg: matcha mot det nedladdade Ortnamn-registret offline istället —
det ger bättre träff på små gårdsnamn och kräver ingen nät-trafik.
"""
import csv
import json
import sys
import time
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PLACES = ROOT / "data" / "places.csv"
CACHE = ROOT / "data" / "geocode-cache.json"
OUT = ROOT / "data" / "geocode-candidates.csv"
UA = {"User-Agent": "Slaktkarta-prototyp/0.1 (hobbyprojekt, släktforskning)"}


def query_nominatim(q: str) -> list:
    url = "https://nominatim.openstreetmap.org/search?" + urllib.parse.urlencode(
        {"q": q, "format": "jsonv2", "countrycodes": "se", "limit": 3}
    )
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.load(r)


def main() -> None:
    limit = int(sys.argv[sys.argv.index("--limit") + 1]) if "--limit" in sys.argv else 10**9
    cache: dict = json.loads(CACHE.read_text(encoding="utf-8")) if CACHE.exists() else {}
    with open(PLACES, encoding="utf-8-sig", newline="") as f:
        rows = list(csv.DictReader(f))

    out_rows = []
    n_new = 0
    for r in rows[:limit]:
        gard, socken = r["gard_giss"].strip(), r["socken_giss"].strip()
        queries = []
        if gard and socken and gard.lower() != socken.lower():
            queries.append(f"{gard}, {socken}, Sverige")
        if socken:
            queries.append(f"{socken}, Sverige")
        if gard:
            queries.append(f"{gard}, Sverige")

        hits: list = []
        for q in queries:
            if q in cache:
                hits = cache[q]
            else:
                try:
                    hits = query_nominatim(q)
                except Exception as e:  # noqa: BLE001 — prototyp: logga och gå vidare
                    print(f"FEL {q}: {e}")
                    hits = []
                cache[q] = hits
                n_new += 1
                time.sleep(1.1)  # Nominatim: max 1 req/s
            if hits:
                break

        if hits:
            h = hits[0]
            out_rows.append({**r, "forslag_lat": h["lat"], "forslag_lon": h["lon"],
                             "forslag_namn": h["display_name"], "sokning": q})
        else:
            out_rows.append({**r, "forslag_lat": "", "forslag_lon": "",
                             "forslag_namn": "", "sokning": queries[0] if queries else ""})
        print(f"{r['plats_norm']}: {out_rows[-1]['forslag_namn'] or 'INGEN TRÄFF'}")

    CACHE.write_text(json.dumps(cache, ensure_ascii=False, indent=1), encoding="utf-8")
    with open(OUT, "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, fieldnames=list(out_rows[0].keys()))
        w.writeheader()
        w.writerows(out_rows)
    print(f"\nNya nätanrop: {n_new}. Skrev {OUT} — granska manuellt innan du för in koordinater.")


if __name__ == "__main__":
    main()
