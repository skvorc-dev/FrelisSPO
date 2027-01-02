#!/usr/bin/env python3
"""Generate site/comparison.md from docs/compatibility/comparison.json (D-96, P1.F13.4a)."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

ISSUE_TEMPLATE_URL = (
    "https://github.com/skvorc-dev/FrelisSPO/issues/new?template=comparison_correction.yml"
)


def format_cell(cell: dict) -> str:
    value = cell["value"]
    source = cell.get("source")
    note = (cell.get("note") or "").strip()

    if value == "not verified":
        return "not verified"

    label = f"[{value}]({source})" if source else value
    if note:
        safe_note = note.replace("|", "\\|").replace("\n", " ").replace("<", "&lt;").replace(">", "&gt;")
        return f"{label} — {safe_note}"
    return label


def section_has_verified_cells(rows: list[dict], product_ids: list[str]) -> bool:
    for row in rows:
        cells = row.get("cells", {})
        for pid in product_ids:
            cell = cells.get(pid)
            if cell and cell.get("value") != "not verified":
                return True
    return False


def render_markdown(data: dict) -> str:
    updated_on = data["updated_on"]
    products = data["products"]
    product_ids = [p["id"] for p in products]
    sections = data["sections"]
    rows = data["rows"]

    lines: list[str] = [
        "# Feature comparison",
        "",
        f"Last updated: `{updated_on}`.",
        "",
        "This table compares **documented features**, not product quality, performance, or suitability. "
        "Frelis SPO's column is derived directly from "
        "[`docs/compatibility/features.json`](https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/compatibility/features.json) "
        "(**planned means unavailable**: `tested`, `provider-verified`, and `release-ready` appear as `yes`; `implemented` and `experimental` appear as `partly`, with scope noted). "
        "Cells for other products stay `not verified` until checked against that product's current official documentation.",
        "",
        f"Found a mistake or an outdated cell? Please [report a comparison correction]({ISSUE_TEMPLATE_URL}) "
        "with a link to the product's official documentation.",
        "",
        "**Cell values:** `yes` (documented and supported), `partly` (supported with scope noted), "
        "`no` (not supported or planned/unavailable), `not applicable`, `not verified` (not yet checked against current docs).",
        "",
    ]

    visible_sections = 0
    for section in sections:
        sec_id = section["id"]
        sec_title = section["title"]
        sec_rows = [r for r in rows if r["section"] == sec_id]
        if not sec_rows or not section_has_verified_cells(sec_rows, product_ids):
            continue

        visible_sections += 1
        lines.append(f"## {sec_title}")
        lines.append("")

        header = "| Feature | " + " | ".join(p["name"] for p in products) + " |"
        separator = "| --- | " + " | ".join("---" for _ in products) + " |"
        lines.append(header)
        lines.append(separator)

        for row in sec_rows:
            feature_name = row["feature"].replace("|", "\\|")
            cells = row["cells"]
            rendered_cells = [format_cell(cells[pid]) for pid in product_ids]
            lines.append(f"| {feature_name} | " + " | ".join(rendered_cells) + " |")

        lines.append("")

    if visible_sections == 0:
        lines.append("_No verified sections yet._")
        lines.append("")

    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description="Generate site/comparison.md from docs/compatibility/comparison.json.")
    parser.add_argument("--input", type=Path, default=root / "docs/compatibility/comparison.json")
    parser.add_argument("--output", type=Path, default=root / "site/comparison.md")
    parser.add_argument("--check", action="store_true", help="Exit non-zero if the output file differs from generated content.")
    args = parser.parse_args(argv)

    data = json.loads(args.input.read_text(encoding="utf-8"))
    rendered = render_markdown(data)

    if args.check:
        if not args.output.is_file():
            print(f"Missing generated file: {args.output}", file=sys.stderr)
            return 1
        actual = args.output.read_text(encoding="utf-8")
        if actual != rendered:
            print(f"{args.output} is out of date. Re-run scripts/generate_comparison.py.", file=sys.stderr)
            return 1
        return 0

    args.output.write_text(rendered, encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
