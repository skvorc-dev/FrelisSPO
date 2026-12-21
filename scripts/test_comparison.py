#!/usr/bin/env python3
"""Unit tests for docs/compatibility/comparison.json validation and generation (P1.F13.4a)."""

from __future__ import annotations

import copy
import json
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SCRIPTS = ROOT / "scripts"
if str(SCRIPTS) not in sys.path:
    sys.path.insert(0, str(SCRIPTS))

import generate_comparison
import validate_repository


class FeatureComparisonTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.features = json.loads((ROOT / "docs/compatibility/features.json").read_text(encoding="utf-8"))
        cls.comparison = json.loads((ROOT / "docs/compatibility/comparison.json").read_text(encoding="utf-8"))

    def test_committed_comparison_json_passes_validation(self) -> None:
        problems = validate_repository.check_feature_comparison(
            self.comparison, self.features, ROOT / "site/comparison.md"
        )
        self.assertEqual([], problems)

    def test_generated_page_equals_committed_site_page(self) -> None:
        expected = generate_comparison.render_markdown(self.comparison)
        actual = (ROOT / "site/comparison.md").read_text(encoding="utf-8")
        self.assertEqual(expected, actual)

    def test_frankenspo_column_matches_features_json(self) -> None:
        for row in self.comparison["rows"]:
            fkey = row["frankenspo_feature_key"]
            if fkey.startswith("provider:"):
                status = self.features["providers"][fkey.removeprefix("provider:")]
            else:
                status = self.features["features"][fkey]
            if status in ("tested", "provider-verified", "release-ready"):
                expected = "yes"
            elif status in ("implemented", "experimental"):
                expected = "partly"
            else:
                expected = "no"
            self.assertEqual(expected, row["cells"]["frankenspo"]["value"], msg=f"Mismatch on {fkey}")

    def test_experimental_provider_needs_a_scope_note(self) -> None:
        data = copy.deepcopy(self.comparison)
        row = next(r for r in data["rows"] if r["frankenspo_feature_key"] == "provider:sqlserver")
        row["cells"]["frankenspo"]["note"] = ""
        problems = validate_repository.check_feature_comparison(data, self.features)
        self.assertTrue(any("'partly' cell requires a note" in p for p in problems), msg=str(problems))

    def test_validator_rejects_missing_link_on_no_and_partly_and_yes(self) -> None:
        for bad_value in ("yes", "partly", "no", "not applicable"):
            data = copy.deepcopy(self.comparison)
            data["rows"][0]["cells"]["efcore"] = {
                "value": bad_value,
                "source": None,
                "checked_on": "2026-11-22",
                "note": "some note" if bad_value == "partly" else None,
            }
            problems = validate_repository.check_feature_comparison(data, self.features)
            self.assertTrue(
                any("requires an https:// source link" in p for p in problems),
                msg=f"Expected missing-link error for value='{bad_value}', got {problems}",
            )

    def test_validator_rejects_missing_checked_on_date(self) -> None:
        data = copy.deepcopy(self.comparison)
        data["rows"][0]["cells"]["dapper"] = {
            "value": "yes",
            "source": "https://github.com/DapperLib/Dapper#readme",
            "checked_on": None,
        }
        problems = validate_repository.check_feature_comparison(data, self.features)
        self.assertTrue(any("requires a YYYY-MM-DD checked_on date" in p for p in problems), msg=str(problems))

    def test_validator_rejects_frankenspo_mismatch_with_features_json(self) -> None:
        data = copy.deepcopy(self.comparison)
        features = copy.deepcopy(self.features)
        features["features"]["views"] = "planned"
        planned_row = next(r for r in data["rows"] if r["frankenspo_feature_key"] == "views")
        planned_row["cells"]["frankenspo"]["value"] = "yes"
        problems = validate_repository.check_feature_comparison(data, features)
        self.assertTrue(any("expected 'no' from features.json" in p for p in problems), msg=str(problems))

    def test_generator_omits_section_whose_cells_are_all_not_verified(self) -> None:
        data = copy.deepcopy(self.comparison)
        data["sections"].append({"id": "empty_section", "title": "Should Not Appear"})
        unverified_cells = {
            p["id"]: {"value": "not verified", "source": None, "checked_on": None}
            for p in data["products"]
        }
        data["rows"].append(
            {
                "section": "empty_section",
                "feature": "Unverified feature",
                "frankenspo_feature_key": "views",
                "cells": unverified_cells,
            }
        )
        md = generate_comparison.render_markdown(data)
        self.assertNotIn("## Should Not Appear", md)
        self.assertIn("## Model and tracking", md)
        self.assertIn("comparison_correction.yml", md)


if __name__ == "__main__":
    unittest.main()
