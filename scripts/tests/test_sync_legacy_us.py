import gzip
import hashlib
import importlib.util
import json
from pathlib import Path
import unittest


spec = importlib.util.spec_from_file_location("sync_legacy_us", Path(__file__).parents[1] / "sync-legacy-us.py")
sync = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sync)
SOURCE = sync.UPSTREAM / "2026-12-18/en-US-legacy"


class LegacyGalleryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.gallery = sync.gallery_data(gzip.decompress((SOURCE / "gallery.html.gz").read_bytes()))
        cls.pages = [json.loads(gzip.decompress(path.read_bytes()))
                     for path in sorted(SOURCE.glob("gallery-*.json.gz"))]
        cls.us = {c["publicCode"]: c for page in cls.pages for c in page["data"]}
        cls.cn = {c["cardNo"].replace("·", "-"): c for c in
                  json.loads((sync.UPSTREAM.parent / "card-catalog.zh-CN.json").read_bytes())["cards"]}

    def test_short_pages_match_prefetched_gallery_not_metadata_count(self):
        cards = sync.verify_pages(self.gallery, self.pages)
        self.assertEqual(1416, self.pages[0]["metadata"]["totalItems"])
        self.assertEqual(1408, len(cards))
        self.assertEqual([], sync.select_set(cards, "LGC"))
        preview = json.loads((SOURCE / "card-catalog.en-US.preview.json").read_bytes())
        self.assertEqual([], preview["cards"])
        self.assertTrue(preview["preview"])
        self.assertFalse(preview["playable"])

    def test_real_print_codes_and_plain_text(self):
        cards = sync.verify_pages(self.gallery, self.pages)
        radiance = sync.select_set(cards, "RAD")
        self.assertEqual(219, len(radiance))
        self.assertIn("RAD-SP1/005", [c["publicCode"] for c in radiance])
        abandon = next(c for c in cards if c["publicCode"] == "UNL-131/219")
        text = sync.card_text(abandon)
        self.assertIn("Abandon", text)
        self.assertIn("Counter a spell.", text)
        self.assertNotIn("<", text)

    def test_missing_page_does_not_look_like_empty_set(self):
        with self.assertRaisesRegex(ValueError, "Incomplete gallery"):
            sync.verify_pages(self.gallery, self.pages[:-1])

    def test_domain_colors_follow_matching_chinese_prints(self):
        matched = self.cn.keys() & self.us.keys()
        singles = {}
        for code in matched:
            domains = [d["id"] for d in self.us[code]["domain"]["values"]]
            colors = self.cn[code]["cardColorList"]
            self.assertEqual(colors, [sync.COLORS[d] for d in domains], code)
            if len(domains) == 1:
                singles[domains[0]] = colors[0]
        self.assertEqual(sync.COLORS, singles)
        for code in ("SFD-001/221", "UNL-131/219", "OGN-066/298", "OGN-119/298", "OGN-066a/298"):
            cn = self.cn[code]
            rarity = self.us[code]["rarity"]["value"]["id"]
            self.assertEqual((cn["rarity"], cn["rarityName"]), sync.RARITIES[rarity])

    def test_gallery_fields_use_might_for_strength_and_power_for_rune_cost(self):
        def convert(code):
            return sync.gallery_card(self.us[code], sync.GALLERY)

        champion = convert("OGN-027/298")
        self.assertEqual(("OGN·027/298", "Darius", "Trifarian"),
                         (champion["cardNo"], champion["cardName"], champion["subTitle"]))
        self.assertEqual((5, 1, 5), (champion["energy"], champion["returnEnergy"], champion["power"]))
        self.assertIn("+2 [Might]", champion["cardEffect"])
        self.assertEqual(["单位", "装备"], convert("VEN-058/166")["cardCategoryNameList"])
        self.assertEqual(["衍生物", "装备"], convert("UNL-T05")["cardCategoryNameList"])
        self.assertEqual("", convert("RAD-R01a")["cardEffect"])
        self.assertIn("\nCounter a spell.", convert("UNL-131/219")["cardEffect"])

    def test_gallery_wins_only_for_matching_print_and_preserves_photo_fields(self):
        original = self.cn["OGN-027/298"]
        alt = self.cn["OGN-027a/298"]
        incoming = sync.gallery_card(self.us["OGN-027/298"], sync.GALLERY)
        merged = sync.merge_cards([original, alt], [incoming])
        self.assertEqual(2, len(merged))
        self.assertEqual("Darius", merged[0]["cardName"])
        self.assertEqual(original["flavorText"], merged[0]["flavorText"])
        self.assertEqual(alt, merged[1])
        self.assertEqual(merged, sync.merge_cards(merged, [incoming]))

    def test_preview_has_distinct_local_prints_and_verifiable_sources(self):
        preview = json.loads(sync.PREVIEW.read_bytes())
        self.assertTrue(preview["preview"])
        self.assertFalse(preview["playable"])
        self.assertEqual(("LGC", 6), (preview["setCode"], preview["setNumber"]))
        cards = {c["cardNo"]: c for c in preview["cards"]}
        self.assertEqual(len(cards), len(preview["cards"]))
        self.assertEqual(preview["total"], len(cards))
        for no in ("029", "041", "056", "095", "135", "171", "205", "214", "223", "239", "252"):
            self.assertIn(f"LGC·{no}/239", cards)
        for no in ("R01a", "R02a", "R03a", "R04a", "R05a", "R06a", "T06", "T07"):
            self.assertIn("LGC·" + no, cards)
        for no, card in cards.items():
            self.assertTrue(card["preview"], no)
            self.assertTrue(no.startswith("LGC·"), no)
            self.assertTrue(card["cardName"], no)
            self.assertIsInstance(card["cardEffect"], str)
            self.assertIn((card["rarity"], card["rarityName"]), sync.RARITIES.values())
            for key in ("energy", "power", "returnEnergy"):
                self.assertIsInstance(card[key], (int, type(None)), no)
            self.assertTrue(set(card["cardColorList"]) <= set(sync.COLORS.values()), no)
            self.assertTrue(set(card["cardCategoryNameList"]) <= {"单位", "法术", "装备", "传奇", "战场", "符文", "衍生物"}, no)
            path, digest = card["source"].split("#sha256=")
            self.assertTrue(path.startswith("data/official/upstream/"), path)
            self.assertEqual(digest, hashlib.sha256((sync.ROOT / path).read_bytes()).hexdigest(), no)
            number = no.split("·")[1].split("/")[0]
            self.assertEqual(f"data/official/preview/lgc/images/{number}.jpg", card["frontImage"])
            image = (sync.ROOT / card["frontImage"]).read_bytes()
            self.assertTrue(image.startswith(b"\xff\xd8") and image.endswith(b"\xff\xd9"), no)
            self.assertLessEqual(len(image), 155 * 1024, no)

    def test_archived_file_and_original_hashes(self):
        manifest = (SOURCE / "SOURCES.txt").read_text(encoding="utf-8").splitlines()
        for path in SOURCE.iterdir():
            if path.name == "SOURCES.txt":
                continue
            data = path.read_bytes()
            self.assertIn(f"sha256 {hashlib.sha256(data).hexdigest()}  {path.name}", manifest)
            if path.suffix == ".gz":
                original = gzip.decompress(data)
                self.assertIn(f"sha256 {hashlib.sha256(original).hexdigest()}  {path.stem} (uncompressed)", manifest)
