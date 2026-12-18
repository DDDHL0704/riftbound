#!/usr/bin/env python3
"""Archive Riot's public US gallery, without changing the playable catalog.

python3 scripts/sync-legacy-us.py --date YYYY-MM-DD
"""
import argparse
from datetime import date, datetime, timezone
import gzip
import hashlib
import html
import json
from pathlib import Path
import re
import subprocess
import time

UPSTREAM = Path(__file__).resolve().parents[1] / "data/official/upstream"
GALLERY = "https://playriftbound.com/en-us/card-gallery/"
API = ("https://content.publishing.riotgames.com/publishing-content/v2.0/public/channel/"
       "riftbound_website/list/riftbound_gallery_cards?locale=en_US&from={}&limit=200")


def gallery_data(raw):
    script = re.search(rb'<script id="__NEXT_DATA__" type="application/json">(.*?)</script>', raw, re.S)
    if not script:
        raise ValueError("Missing gallery page data")
    blades = json.loads(script[1])["props"]["pageProps"]["page"]["blades"]
    gallery = next(b for b in blades if b["type"] == "riftboundCardGallery")
    if not any(s["id"] == "LGC" for s in gallery["sets"]["items"]):
        raise ValueError("LGC is missing from the set list")
    return gallery


def verify_pages(gallery, pages):
    # Riot can return fewer than 200 cards even before the last page.
    # Compare the actual records with the site's prefetched list, not totalItems.
    cards = gallery["cards"]
    meta = cards["async"]["metadata"]
    if not meta["prefetchAll"] or len(pages) != meta["totalPages"] or not pages:
        raise ValueError("Incomplete gallery pagination")
    rows = []
    for index, page in enumerate(pages):
        current = page["metadata"]
        if (current["from"] != index * 200 or current["limit"] != 200
                or current["locale"] != "en-us" or current["totalItems"] != meta["totalItems"]
                or current["totalPages"] != len(pages)):
            raise ValueError("Inconsistent gallery pagination")
        rows.extend(page["data"])
    by_code = {c["publicCode"]: c for c in rows}
    if not rows or len(by_code) != len(rows):
        raise ValueError("Empty gallery or duplicate print codes")
    if len(rows) != len(cards["items"]) or by_code != {c["publicCode"]: c for c in cards["items"]}:
        raise ValueError("Gallery changed during sync or incomplete API results")
    return rows


def select_set(rows, code):
    return sorted((c for c in rows if c["set"]["value"]["id"] == code),
                  key=lambda c: c["publicCode"])


def card_text(card):
    body = (card.get("text") or {}).get("richText", {}).get("body", "")
    plain = html.unescape(re.sub(r"<[^>]+>", " ", body))
    return f"{card['publicCode']}  {card['name']}\n{' '.join(plain.split())}".rstrip()


def archive(destination, webpage, responses):
    gallery = gallery_data(webpage[0])
    pages = [json.loads(raw) for raw, _ in responses]
    rows = verify_pages(gallery, pages)
    legacy = select_set(rows, "LGC")
    total = gallery["cards"]["async"]["metadata"]["totalItems"]
    summary = (f"Card Gallery (en-US)  {GALLERY}\n"
               f"API totalItems={total}, returned={len(rows)}, LGC={len(legacy)}\n"
               "Counts cover visible records only. Preview only, never promoted.\n")
    destination.mkdir(parents=True, exist_ok=False)
    sources = [summary]

    def save(name, url, response, text):
        raw, stamp = response
        compressed = gzip.compress(raw, mtime=0)
        (destination / (name + ".gz")).write_bytes(compressed)
        plain = destination / Path(name).with_suffix(".txt")
        plain.write_text(text.rstrip() + "\n", encoding="utf-8")
        sources.append(f"{name}  {stamp}  {url}\n"
                       f"sha256 {hashlib.sha256(raw).hexdigest()}  {name} (uncompressed)\n"
                       f"sha256 {hashlib.sha256(compressed).hexdigest()}  {name}.gz\n"
                       f"sha256 {hashlib.sha256(plain.read_bytes()).hexdigest()}  {plain.name}\n")

    sets = "\n".join(f"{s['id']}  {s['name']}" for s in gallery["sets"]["items"])
    save("gallery.html", GALLERY, webpage, summary + sets + "\n\n"
         + "\n\n".join(map(card_text, legacy)))
    for page, response in zip(pages, responses):
        offset = page["metadata"]["from"]
        save(f"gallery-{offset:04d}.json", API.format(offset), response,
             "\n\n".join(map(card_text, page["data"])))
    preview = destination / "card-catalog.en-US.preview.json"
    preview.write_text(json.dumps(dict(source=GALLERY, fetchedAt=webpage[1], setCode="LGC",
                                       preview=True, playable=False, cards=legacy),
                                  ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    sources.append(f"sha256 {hashlib.sha256(preview.read_bytes()).hexdigest()}  {preview.name}\n")
    (destination / "SOURCES.txt").write_text("\n".join(sources), encoding="utf-8")
    print(summary, end="")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--date", type=date.fromisoformat, required=True)
    destination = UPSTREAM / parser.parse_args().date.isoformat() / "en-US-legacy"
    if destination.exists():
        raise SystemExit("Snapshot already exists. Use a new date.")

    def read(url):
        data = subprocess.check_output(["curl", "--noproxy", "*", "-fsSL", "--max-time", "45", url])
        return data, datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    webpage = read(GALLERY)
    pages = []
    for index in range(gallery_data(webpage[0])["cards"]["async"]["metadata"]["totalPages"]):
        time.sleep(3)
        pages.append(read(API.format(index * 200)))
    archive(destination, webpage, pages)


if __name__ == "__main__":
    main()
