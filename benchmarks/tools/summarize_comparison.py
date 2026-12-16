#!/usr/bin/env python3
"""Summarize comparison benchmark results into Markdown tables (card P1.F13.2, D-96).

Python standard library only. Reads comparison JSON results (`results.json` and/or
BenchmarkDotNet `*-report*.json` plus optional `environment.json`) from a release
directory and generates a Markdown report with:
  - Environment block (hardware, OS, .NET SDK, database versions, pinned package versions, date)
  - Per-database and per-scenario table of medians, ratios to the hand-written `adonet` baseline,
    allocated memory, and spread (IQR and min-max)
  - Explicit `not available` rows for unsupported scenarios or missing database providers
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

BASELINE_ID = "adonet"

SCENARIO_ORDER = (
    "GetByKeyHit",
    "GetByKeyMiss",
    "List1",
    "List10",
    "List100",
    "List1000",
    "Projection",
    "FilterOrderPage",
    "Include10x10",
    "Insert1",
    "Insert100",
    "Insert1000",
    "Update1",
    "Update100",
    "Delete100",
    "ColdStart",
)

PROVIDER_LABELS = {
    "sqlite": "SQLite (durability not recorded)",
    "sqlite-full": "SQLite WAL (synchronous=FULL)",
    "sqlite-normal": "SQLite WAL (synchronous=NORMAL)",
    "sqlite-memory": "SQLite (shared in-memory)",
    "postgresql": "PostgreSQL",
    "sqlserver": "SQL Server",
}


class SummaryError(Exception):
    """Raised when input results are missing or malformed."""


@dataclass
class CellMetric:
    """Measured or not-available cell for one (provider, scenario, subject)."""

    subject_id: str
    library: str = ""
    status: str = "ok"  # "ok" or "not_available"
    reason: str = ""
    samples_ns: list[float] = field(default_factory=list)
    median_ns: float | None = None
    min_ns: float | None = None
    max_ns: float | None = None
    iqr_ns: float | None = None
    allocated_bytes: int | None = None

    def compute_stats(self) -> None:
        if self.status != "ok":
            return
        if self.samples_ns:
            ordered = sorted(float(x) for x in self.samples_ns)
            self.median_ns = compute_median(ordered)
            self.min_ns = ordered[0]
            self.max_ns = ordered[-1]
            self.iqr_ns = compute_iqr(ordered)


def compute_median(sorted_values: list[float]) -> float:
    if not sorted_values:
        raise ValueError("cannot compute median of empty sequence")
    n = len(sorted_values)
    mid = n // 2
    if n % 2 == 1:
        return sorted_values[mid]
    return (sorted_values[mid - 1] + sorted_values[mid]) / 2.0


def compute_percentile(sorted_values: list[float], p: float) -> float:
    if not sorted_values:
        raise ValueError("cannot compute percentile of empty sequence")
    if len(sorted_values) == 1:
        return sorted_values[0]
    pos = (len(sorted_values) - 1) * p
    low = int(pos)
    high = min(low + 1, len(sorted_values) - 1)
    frac = pos - low
    return sorted_values[low] * (1.0 - frac) + sorted_values[high] * frac


def compute_iqr(sorted_values: list[float]) -> float:
    if not sorted_values:
        raise ValueError("cannot compute IQR of empty sequence")
    return max(0.0, compute_percentile(sorted_values, 0.75) - compute_percentile(sorted_values, 0.25))


def compute_ratio(subject_ns: float | None, baseline_ns: float | None) -> float | None:
    if subject_ns is None or baseline_ns is None or baseline_ns <= 0:
        return None
    return subject_ns / baseline_ns


def format_time(nanoseconds: float | None) -> str:
    if nanoseconds is None:
        return "–"
    if nanoseconds >= 1_000_000:
        return f"{nanoseconds / 1_000_000:,.2f} ms"
    if nanoseconds >= 1_000:
        return f"{nanoseconds / 1_000:,.2f} µs"
    return f"{nanoseconds:,.0f} ns"


def format_bytes(allocated: int | None) -> str:
    if allocated is None:
        return "–"
    if allocated >= 1024 * 1024:
        return f"{allocated / (1024 * 1024):,.2f} MB"
    if allocated >= 1024:
        return f"{allocated / 1024:,.2f} KB"
    return f"{allocated:,} B"


def format_ratio(value: float | None) -> str:
    if value is None:
        return "–"
    return f"{value:.2f}x"


def format_spread(cell: CellMetric) -> str:
    if cell.status != "ok" or cell.min_ns is None or cell.max_ns is None:
        return "–"
    iqr_text = format_time(cell.iqr_ns) if cell.iqr_ns is not None else "–"
    return f"IQR {iqr_text} ({format_time(cell.min_ns)} – {format_time(cell.max_ns)})"


def result_group(provider: str, storage: str | None, synchronous: str | None = None) -> str:
    if provider != "sqlite":
        return provider
    if synchronous in ("FULL", "NORMAL"):
        return f"sqlite-{synchronous.lower()}"
    if storage == "InMemoryShared":
        return "sqlite-memory"
    return "sqlite"


def parse_comparison_json(data: dict[str, Any]) -> tuple[dict[str, Any], dict[str, dict[str, list[CellMetric]]]]:
    """Parse a comparison results JSON object into (environment, provider -> scenario -> [CellMetric])."""
    env = dict(data.get("environment") or {})
    provider_name = str(data.get("provider") or "sqlite").lower()
    scenarios_map: dict[str, list[CellMetric]] = {}

    for entry in data.get("results") or []:
        scenario = str(entry["scenario"])
        subject_id = str(entry["subjectId"])
        library = str(entry.get("library") or subject_id)
        not_avail = bool(entry.get("notAvailable"))
        status = "not_available" if not_avail else str(entry.get("status") or "ok")
        reason = str(entry.get("reason") or "")
        raw_samples = entry.get("samplesNs") if entry.get("samplesNs") is not None else entry.get("runsNs")
        samples = [float(x) for x in (raw_samples or [])]
        median_ns = float(entry["medianNs"]) if entry.get("medianNs") is not None else None
        min_ns = float(entry["minNs"]) if entry.get("minNs") is not None else None
        max_ns = float(entry["maxNs"]) if entry.get("maxNs") is not None else None
        iqr_ns = float(entry["iqrNs"]) if entry.get("iqrNs") is not None else None
        allocated = int(entry["allocatedBytes"]) if entry.get("allocatedBytes") is not None else None

        cell = CellMetric(
            subject_id=subject_id,
            library=library,
            status=status,
            reason=reason,
            samples_ns=samples,
            median_ns=median_ns,
            min_ns=min_ns,
            max_ns=max_ns,
            iqr_ns=iqr_ns,
            allocated_bytes=allocated,
        )
        if samples:
            cell.compute_stats()
        scenarios_map.setdefault(scenario, []).append(cell)

    group = result_group(provider_name, data.get("storageMode"), data.get("sqliteSynchronous"))
    return env, {group: scenarios_map}


def parse_bdn_report(data: dict[str, Any], provider_name: str = "sqlite") -> tuple[dict[str, Any], dict[str, dict[str, list[CellMetric]]]]:
    """Parse a BenchmarkDotNet JSON report into (environment, provider -> scenario -> [CellMetric])."""
    host = data.get("HostEnvironmentInfo") or {}
    env: dict[str, Any] = {}
    if host.get("CpuInfo"):
        env["cpu"] = host["CpuInfo"]
    if host.get("OsVersion"):
        env["os"] = host["OsVersion"]
    if host.get("DotNetSdkVersion"):
        env["dotnetSdk"] = host["DotNetSdkVersion"]

    groups: dict[str, dict[str, list[CellMetric]]] = {}
    for bench in data.get("Benchmarks") or []:
        scenario = str(bench.get("Method") or "")
        params_text = str(bench.get("Parameters") or "")
        parameters = dict(tuple(part.strip() for part in item.split("=", 1))
                          for item in params_text.split("&") if "=" in item)
        subject_id = parameters.get("SubjectId", "unknown")
        storage = parameters.get("StorageMode")
        synchronous = {"TempFile": "FULL", "TempFileNormal": "NORMAL"}.get(storage)
        group = result_group(provider_name, storage, synchronous)
        stats = bench.get("Statistics") or {}
        mem = bench.get("Memory") or {}
        samples = [float(x) for x in (stats.get("OriginalValues") or [])]
        median_ns = float(stats["Median"]) if stats.get("Median") is not None else None
        min_ns = float(stats["Min"]) if stats.get("Min") is not None else None
        max_ns = float(stats["Max"]) if stats.get("Max") is not None else None
        q1 = float(stats["Q1"]) if stats.get("Q1") is not None else None
        q3 = float(stats["Q3"]) if stats.get("Q3") is not None else None
        iqr_ns = max(0.0, q3 - q1) if q1 is not None and q3 is not None else None
        allocated = int(mem["BytesAllocatedPerOperation"]) if mem.get("BytesAllocatedPerOperation") is not None else None

        cell = CellMetric(
            subject_id=subject_id,
            library=subject_id,
            status="ok",
            samples_ns=samples,
            median_ns=median_ns,
            min_ns=min_ns,
            max_ns=max_ns,
            iqr_ns=iqr_ns,
            allocated_bytes=allocated,
        )
        if samples and cell.median_ns is None:
            cell.compute_stats()
        groups.setdefault(group, {}).setdefault(scenario, []).append(cell)

    return env, groups


def _merge_env_dict(target: dict[str, Any], source: dict[str, Any]) -> None:
    for k, v in source.items():
        if k == "packages" and isinstance(v, dict):
            target.setdefault("packages", {}).update(v)
        elif k == "databases" and isinstance(v, dict):
            target.setdefault("databases", {}).update(v)
        elif k == "databaseEngine" and v:
            prov = str(source.get("provider") or "database")
            target.setdefault("databases", {})[prov] = str(v)
        elif k == "cpuCores" and v and "cpu" not in target:
            target["cpu"] = f"{v} logical cores"
        elif v and k not in target:
            target[k] = v


def load_release_dir(input_path: str | Path) -> tuple[dict[str, Any], dict[str, dict[str, list[CellMetric]]]]:
    """Load all results under a directory or single JSON file."""
    root = Path(input_path)
    if not root.exists():
        raise SummaryError(f"input path '{root}' does not exist")

    merged_env: dict[str, Any] = {}
    merged_providers: dict[str, dict[str, list[CellMetric]]] = {}

    if root.is_file():
        files = [root]
    else:
        for env_file in sorted(root.rglob("environment.json")):
            _merge_env_dict(merged_env, json.loads(env_file.read_text(encoding="utf-8")))
        files = sorted(p for p in root.rglob("*.json") if p.name != "environment.json" and p.name != "correctness.json")

    if not files:
        raise SummaryError(f"no result JSON files found under '{root}'")

    for path in files:
        data = json.loads(path.read_text(encoding="utf-8"))
        if "results" in data:
            env, providers = parse_comparison_json(data)
        elif "Benchmarks" in data:
            parent_name = path.parent.name.lower()
            provider_guess = parent_name if parent_name in PROVIDER_LABELS else "sqlite"
            env, providers = parse_bdn_report(data, provider_guess)
        else:
            continue

        _merge_env_dict(merged_env, env)

        for prov, scen_map in providers.items():
            target_scen = merged_providers.setdefault(prov, {})
            for scen, cells in scen_map.items():
                existing = {c.subject_id: c for c in target_scen.get(scen, [])}
                for cell in cells:
                    existing[cell.subject_id] = cell
                target_scen[scen] = list(existing.values())

    if not merged_providers:
        raise SummaryError(f"no comparison results found under '{root}'")

    return merged_env, merged_providers


def render_markdown(
    environment: dict[str, Any],
    providers: dict[str, dict[str, list[CellMetric]]],
    title: str = "Comparison Benchmark Summary",
) -> str:
    lines = [f"# {title}", ""]

    # Environment block
    lines += ["## Environment", ""]
    lines.append(f"- **Date (UTC):** {environment.get('dateUtc', 'not recorded')}")
    lines.append(f"- **Hardware / CPU:** {environment.get('cpu', 'not recorded')}")
    lines.append(f"- **Operating System:** {environment.get('os', 'not recorded')}")
    lines.append(f"- **.NET SDK / Runtime:** {environment.get('dotnetSdk', 'not recorded')}")

    databases = environment.get("databases") or {}
    if databases:
        db_parts = [f"{PROVIDER_LABELS.get(k.lower(), k)}: `{v}`" for k, v in sorted(databases.items())]
        lines.append(f"- **Databases:** {', '.join(db_parts)}")

    packages = environment.get("packages") or {}
    if packages:
        pkg_parts = [f"`{k}` `{v}`" for k, v in sorted(packages.items())]
        lines.append(f"- **Pinned Packages:** {', '.join(pkg_parts)}")
    lines.append("")

    ordered_providers = sorted(
        providers.keys(),
        key=lambda p: list(PROVIDER_LABELS).index(p) if p in PROVIDER_LABELS else len(PROVIDER_LABELS),
    )

    for prov in ordered_providers:
        prov_label = PROVIDER_LABELS.get(prov, prov)
        lines += [f"## {prov_label}", ""]
        scen_map = providers[prov]

        ordered_scenarios = sorted(
            scen_map.keys(),
            key=lambda s: SCENARIO_ORDER.index(s) if s in SCENARIO_ORDER else 999,
        )

        for scenario in ordered_scenarios:
            cells = scen_map[scenario]
            baseline_cell = next((c for c in cells if c.subject_id == BASELINE_ID and c.status == "ok"), None)
            baseline_ns = baseline_cell.median_ns if baseline_cell else None

            lines += [
                f"### {scenario} ({prov_label})",
                "",
                "| Subject | Library | Median | Ratio vs ADO.NET | Allocated | Spread | Status |",
                "| --- | --- | ---: | ---: | ---: | --- | --- |",
            ]

            for cell in cells:
                if cell.status != "ok":
                    reason_text = f"not available ({cell.reason})" if cell.reason else "not available"
                    lines.append(
                        f"| `{cell.subject_id}` | {cell.library or cell.subject_id} | – | – | – | – | {reason_text} |"
                    )
                else:
                    ratio_val = compute_ratio(cell.median_ns, baseline_ns)
                    lines.append(
                        f"| `{cell.subject_id}` "
                        f"| {cell.library or cell.subject_id} "
                        f"| {format_time(cell.median_ns)} "
                        f"| {format_ratio(ratio_val)} "
                        f"| {format_bytes(cell.allocated_bytes)} "
                        f"| {format_spread(cell)} "
                        f"| ok |"
                    )
            lines.append("")

    return "\n".join(lines)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--input", required=True, help="release results directory or JSON file")
    parser.add_argument("--output", help="path to write the generated Markdown summary")
    parser.add_argument("--title", default="Comparison Benchmark Summary", help="Markdown H1 title")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        env, providers = load_release_dir(args.input)
        markdown = render_markdown(env, providers, title=args.title)
        if args.output:
            out_path = Path(args.output)
            out_path.parent.mkdir(parents=True, exist_ok=True)
            out_path.write_text(markdown, encoding="utf-8")
        else:
            print(markdown)
        return 0
    except SummaryError as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
