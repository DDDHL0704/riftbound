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
