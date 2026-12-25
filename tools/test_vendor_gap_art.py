#!/usr/bin/env python3
"""Checks for the two decisions in vendor-gap-art.py that put art on this site. No network."""

import datetime
import importlib.util
import pathlib
import unittest

spec = importlib.util.spec_from_file_location(
    "vendor_gap_art", pathlib.Path(__file__).with_name("vendor-gap-art.py"))
art = importlib.util.module_from_spec(spec)
spec.loader.exec_module(art)


class VendorGapArt(unittest.TestCase):
    def test_every_promo_series_is_spelled_as_limitless_spells_it(self):
        spelled = {c: art.published_code(c) for c in ("PROMO-A", "PROMO-C", "PROMO-D", "B4a")}
        self.assertEqual(
            {"PROMO-A": "P-A", "PROMO-C": "P-C", "PROMO-D": "P-D", "B4a": "B4a"}, spelled)

    def test_only_a_recent_set_may_be_copied(self):
        sets = {"C": [{"code": "NEW", "releaseDate": "2026-12-16"},
                      {"code": "EDGE", "releaseDate": "2026-11-24"},
                      {"code": "OLD", "releaseDate": "2026-11-23"},
                      {"code": "UNDATED"}]}
        self.assertEqual({"NEW", "EDGE"}, art.recent_sets(sets, datetime.date(2026, 12, 24)))


if __name__ == "__main__":
    unittest.main()
