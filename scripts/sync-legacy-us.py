#!/usr/bin/env python3
"""Archive Riot's US gallery and update the gallery-only Legacy preview.

python3 scripts/sync-legacy-us.py --date YYYY-MM-DD
Use --from-archive to retry the preview step. New card images require ImageMagick 7.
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
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
UPSTREAM = ROOT / "data/official/upstream"
PREVIEW = ROOT / "data/official/preview/lgc.json"
GALLERY = "https://playriftbound.com/en-us/card-gallery/"
API = ("https://content.publishing.riotgames.com/publishing-content/v2.0/public/channel/"
       "riftbound_website/list/riftbound_gallery_cards?locale=en_US&from={}&limit=200")

# Matched by print number against card-catalog.zh-CN.json in test_sync_legacy_us.
COLORS = {"fury": "red", "calm": "green", "mind": "blue", "body": "orange",
          "chaos": "purple", "order": "yellow", "colorless": "colorless"}
RARITIES = {"common": ("rune_dust", "普通"), "uncommon": ("rune_glimmer", "不凡"),
            "rare": ("rune_shard", "稀有"), "epic": ("rune_core", "史诗"),
            "showcase": ("rune_legend", "异画")}
TYPES = {"unit": ("unit", "单位"), "spell": ("spell", "法术"), "gear": ("equipment", "装备"),
         "legend": ("legendary", "传奇"), "battlefield": ("battlefield", "战场"), "rune": ("rune", "符文")}


def read(url):
    data = subprocess.check_output(["curl", "--noproxy", "*", "-fsSL", "--max-time", "45", url])
    return data, datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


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


def effect_text(card):
    body = (card.get("text") or {}).get("richText", {}).get("body", "")
    body = re.sub(r"<(?:br\s*/?|/p)>", "\n", body, flags=re.I)
    plain = html.unescape(re.sub(r"<[^>]+>", "", body)).strip()
    if plain == "[NO TEXT]":
        return ""
    icons = {"might": "Might", "exhaust": "Exhaust", "rune_rainbow": "A"}
    icons.update({"rune_" + domain: domain.title() for domain in COLORS})
    plain = re.sub(r":rb_energy_(\d+):", r"[\1]", plain)
    return re.sub(r":rb_(\w+):", lambda m: f"[{icons[m[1]]}]" if m[1] in icons else m[0], plain)


def gallery_card(card, source):
    def value(key):
        return card.get(key, {}).get("value", {}).get("id")

    types = [t["id"] for t in card["cardType"]["type"]]
    supers = {t["id"] for t in card["cardType"].get("superType", [])}
    # Riot sometimes omits a type from the filters (e.g. Gear on VEN-058/166).
    description = card["cardImage"].get("accessibilityText", "")
    if description.startswith("Riftbound "):
        for name in description.partition(":")[0].removeprefix("Riftbound ").lower().split(", "):
            if name in TYPES and name not in types:
                types.append(name)
    categories = [TYPES[t][0] for t in types]
    labels = [TYPES[t][1] for t in types]
    if "token" in supers:
        labels.insert(0, "衍生物")
        categories = ["indicator_" + c for c in categories]
    elif "champion" in supers and "unit" in types:
        categories[types.index("unit")] = "hero_unit"
    elif "signature" in supers:
        categories = ["exclusive_" + c for c in categories]
    tags = card.get("tags", {}).get("tags", [])
    hero = card["name"] if "champion" in supers and "unit" in types else ""
    if ("legend" in types or "signature" in supers) and len(tags) == 1:
        hero = tags[0]
    rarity, rarity_name = RARITIES[value("rarity")]
    return dict(locale="en-US", cardNo=card["publicCode"].replace("-", "·", 1), cardName=card["name"],
                subTitle=card.get("subtitle", ""), cardCategoryList=categories, cardCategoryNameList=labels,
                cardColorList=[COLORS[d["id"]] for d in card["domain"]["values"]],
                hero=hero, tag="|".join(t for t in tags if t != hero),
                artist="|".join(a["label"] for a in card["illustrator"]["values"]),
                energy=value("energy"), returnEnergy=value("power"), power=value("might"),
                cardEffect=effect_text(card), rarity=rarity, rarityName=rarity_name, preview=True, source=source)


def merge_cards(current, incoming):
    # Keep photo-only prints and fields absent from the gallery, such as flavor text.
    by_no = {card["cardNo"]: card for card in current}
    for card in incoming:
        no = card["cardNo"]
        if by_no.get(no, {}).get("locale") == "zh-CN":
            continue
        by_no[no] = {**by_no.get(no, {}), **card}
    return [by_no[no] for no in sorted(by_no)]


def update_preview(snapshot):
    raw = snapshot.read_bytes()
    rows = select_set(json.loads(raw)["cards"], "LGC")
    if not rows:
        return
    source = f"{snapshot.relative_to(ROOT).as_posix()}#sha256={hashlib.sha256(raw).hexdigest()}"
    preview = json.loads(PREVIEW.read_bytes())
    # Merge by full print code before downloading. Only accepted US rows may update images.
    rows_by_no = {row["publicCode"].replace("-", "·", 1): row for row in rows}
    preview["cards"] = merge_cards(preview["cards"], (gallery_card(row, source) for row in rows))
    # Finish all downloads before replacing the images referenced by the current catalog.
    images = PREVIEW.parent / "lgc/images"
    with tempfile.TemporaryDirectory(dir=PREVIEW.parent) as tmp:
        for card in preview["cards"]:
            if card["source"] != source:
                continue
            row = rows_by_no[card["cardNo"]]
            number = row["publicCode"].removeprefix("LGC-").split("/")[0]
            url = row["cardImage"]["url"]
            if not re.fullmatch(r"[A-Za-z0-9*]+", number) or not url.startswith("https://cmsassets.rgpub.io/"):
                raise ValueError(f"Check Riot print code and image URL for {row['publicCode']}")
            time.sleep(3)
            image, _ = read(url)
            path = images / (number + ".jpg")
            subprocess.run(["magick", "-", "-strip", "-quality", "95", "-define", "jpeg:extent=150KB",
                            str(Path(tmp) / path.name)], input=image, check=True)
            card["frontImage"] = path.relative_to(ROOT).as_posix()
        preview["total"] = len(preview["cards"])
        for image in Path(tmp).glob("*.jpg"):
            image.replace(images / image.name)
        updated = Path(tmp) / PREVIEW.name
        updated.write_text(json.dumps(preview, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        updated.replace(PREVIEW)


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
    parser.add_argument("--from-archive", action="store_true")
    args = parser.parse_args()
    destination = UPSTREAM / args.date.isoformat() / "en-US-legacy"
    snapshot = destination / "card-catalog.en-US.preview.json"
    if args.from_archive:
        update_preview(snapshot)
        return
    if destination.exists():
        raise SystemExit("Snapshot already exists. Use a new date or --from-archive.")

    webpage = read(GALLERY)
    pages = []
    for index in range(gallery_data(webpage[0])["cards"]["async"]["metadata"]["totalPages"]):
        time.sleep(3)
        pages.append(read(API.format(index * 200)))
    archive(destination, webpage, pages)
    update_preview(snapshot)


if __name__ == "__main__":
    main()
