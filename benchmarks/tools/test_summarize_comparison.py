#!/usr/bin/env python3
"""Unit tests for benchmarks/tools/summarize_comparison.py (card P1.F13.2)."""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from summarize_comparison import (
    CellMetric,
    SummaryError,
    compute_iqr,
    compute_median,
    compute_ratio,
    format_ratio,
    format_spread,
    load_release_dir,
    main,
    render_markdown,
)


class SummarizeComparisonTests(unittest.TestCase):
    def test_median_and_iqr_and_spread_calculation(self) -> None:
        # 5 samples in nanoseconds: 100_000, 120_000, 150_000, 180_000, 200_000
        samples = [200_000.0, 100_000.0, 150_000.0, 120_000.0, 180_000.0]
        ordered = sorted(samples)
        self.assertEqual(150_000.0, compute_median(ordered))
        self.assertEqual(60_000.0, compute_iqr(ordered))  # Q3 (180_000) - Q1 (120_000)

        cell = CellMetric(
            subject_id="frankenspo-short-tracked",
            library="FrankenSPO",
            status="ok",
            samples_ns=samples,
            allocated_bytes=4096,
        )
        cell.compute_stats()
        self.assertEqual(150_000.0, cell.median_ns)
        self.assertEqual(100_000.0, cell.min_ns)
        self.assertEqual(200_000.0, cell.max_ns)
        self.assertEqual(60_000.0, cell.iqr_ns)
        self.assertEqual("IQR 60.00 µs (100.00 µs – 200.00 µs)", format_spread(cell))

    def test_even_sample_count_median(self) -> None:
        self.assertEqual(150.0, compute_median([100.0, 140.0, 160.0, 200.0]))

    def test_ratio_to_baseline_calculation(self) -> None:
        self.assertAlmostEqual(1.5, compute_ratio(150_000.0, 100_000.0))
        self.assertEqual("1.50x", format_ratio(compute_ratio(150_000.0, 100_000.0)))
        self.assertIsNone(compute_ratio(None, 100_000.0))
        self.assertIsNone(compute_ratio(150_000.0, None))
        self.assertIsNone(compute_ratio(150_000.0, 0.0))
        self.assertEqual("–", format_ratio(None))

    def test_missing_not_available_cell_and_markdown_rendering(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "environment.json").write_text(
                json.dumps(
                    {
                        "dateUtc": "2026-11-23T07:00:00Z",
                        "cpu": "Test CPU",
                        "os": "Linux",
                        "dotnetSdk": "10.0.100",
                        "databases": {"sqlite": "3.46.1", "postgresql": "18.0"},
                        "packages": {"Dapper": "2.1.89", "EF Core": "10.0.15"},
                    }
                ),
                encoding="utf-8",
            )
            pg_dir = root / "postgresql"
            pg_dir.mkdir()
            (pg_dir / "results.json").write_text(
                json.dumps(
                    {
                        "provider": "postgresql",
                        "results": [
                            {
                                "scenario": "Include10x10",
                                "subjectId": "adonet",
                                "library": "ADO.NET",
                                "status": "ok",
                                "samplesNs": [100_000, 110_000, 120_000],
                                "allocatedBytes": 2048,
                            },
                            {
                                "scenario": "Include10x10",
                                "subjectId": "frankenspo-short-tracked",
                                "library": "FrankenSPO",
                                "status": "ok",
                                "samplesNs": [150_000, 165_000, 180_000],
                                "allocatedBytes": 4096,
                            },
                            {
                                "scenario": "Include10x10",
                                "subjectId": "dapper",
                                "library": "Dapper",
                                "status": "not_available",
                                "reason": "micro-ORM without navigation-graph Include",
                            },
                        ],
                    }
                ),
                encoding="utf-8",
            )

            out_md = root / "summary.md"
            exit_code = main(["--input", str(root), "--output", str(out_md)])
            self.assertEqual(0, exit_code)

            text = out_md.read_text(encoding="utf-8")
            self.assertIn("## Environment", text)
            self.assertIn("Test CPU", text)
            self.assertIn("PostgreSQL: `18.0`", text)
            self.assertIn("### Include10x10 (PostgreSQL)", text)
            self.assertIn("| `adonet` | ADO.NET | 110.00 µs | 1.00x | 2.00 KB |", text)
            self.assertIn("| `frankenspo-short-tracked` | FrankenSPO | 165.00 µs | 1.50x | 4.00 KB |", text)
            self.assertIn(
                "| `dapper` | Dapper | – | – | – | – | not available (micro-ORM without navigation-graph Include) |",
                text,
            )

    def test_sqlite_file_durability_groups_have_separate_baselines(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for mode, baseline_ns in (("FULL", 100_000), ("NORMAL", 20_000)):
                mode_dir = root / mode.lower()
                mode_dir.mkdir()
                (mode_dir / "results.json").write_text(json.dumps({
                    "provider": "sqlite",
                    "sqliteSynchronous": mode,
                    "results": [
                        {"scenario": "Insert1", "subjectId": "adonet", "samplesNs": [baseline_ns]},
                        {"scenario": "Insert1", "subjectId": "spo", "samplesNs": [2 * baseline_ns]},
                    ],
                }), encoding="utf-8")

            output = root / "summary.md"
            self.assertEqual(0, main(["--input", str(root), "--output", str(output)]))
            text = output.read_text(encoding="utf-8")
            self.assertLess(text.index("## SQLite WAL (synchronous=FULL)"),
                            text.index("## SQLite WAL (synchronous=NORMAL)"))
            self.assertIn("| `spo` | spo | 200.00 µs | 2.00x |", text)
            self.assertIn("| `spo` | spo | 40.00 µs | 2.00x |", text)

    def test_empty_or_missing_input_fails_cleanly(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaises(SummaryError):
                load_release_dir(Path(tmp) / "nonexistent")
            with self.assertRaises(SummaryError):
                load_release_dir(Path(tmp))


if __name__ == "__main__":
    unittest.main()
