#!/usr/bin/env python3
"""EF Core speed gate (D-96, D-108): compare FrankenSPO with EF Core from BenchmarkDotNet JSON reports.

Python standard library only. Subcommands:

  slower  RESULTS_DIR [--scenarios standard|lob|all]
      Print, one per line, the scenario classes in which FrankenSPO's median is slower than EF Core's.
      The workflow reruns exactly these classes once.

  crashed RESULTS_DIR
      Print, one per line, the scenario classes with a benchmark that has no median (it crashed or never ran).
      The workflow reruns exactly these classes once, and the gate fails if the crash stays.

  compare --first RESULTS_DIR [--rerun RESULTS_DIR] [--summary FILE] [--scenarios standard|lob|all]
          [--hand-written-limit RATIO] [--reference-only | --report-only] [--title TEXT --note TEXT]
      Compare the medians, write a Markdown ratio table (to FILE, for example $GITHUB_STEP_SUMMARY, and to stdout)
      and exit 1 when the gate fails. A case that was slower than EF Core in the first run is judged by the rerun:
      the gate fails only when the rerun is still more than 5 % slower. Dapper is reported, never gated.
      With --reference-only the table is written without a verdict and the exit code is 0 (committed baselines);
      a rerun, if given, is shown the same way.
      With --report-only the table keeps the verdict of each case ("ahead" or "behind" EF Core) and the exit code is 0
      whatever the table shows, also for a missing scenario or method (the PostgreSQL run, D-144, which has no EF Core).
      --scenarios chooses the classes: the five standard ones of the gate (default), the line-of-business ones (card
      P1.F6.1), or both. A scenario with a HandWritten method (get by key) also shows FrankenSPO / HandWritten; with
      --hand-written-limit 2 a gated run fails when a case is more than twice the hand-written ADO.NET time (D-105 (7)).
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import dataclass, field
from pathlib import Path

# The five standard scenario classes of the gate (D-108). Large-model and PostgreSQL benchmarks are not part of it.
SCENARIOS = (
    "InsertBenchmarks",
    "GetByKeyBenchmarks",
    "UpdateBenchmarks",
    "QueryFilterBenchmarks",
    "ProjectionBenchmarks",
)
# The line-of-business scenario classes (card P1.F6.1). Each runs in the modes Plain, Company and Secured, and the
# case's parameters name the mode and the provider (for example "Mode=Secured, Provider=Sqlite").
LOB_SCENARIOS = (
    "LobGetByKeyBenchmarks",
    "LobListBenchmarks",
    "LobReadOnlyListBenchmarks",
    "LobPageBenchmarks",
    "LobIncludeBenchmarks",
    "LobCommitOneBenchmarks",
    "LobCommitTenBenchmarks",
)
SCENARIO_SETS = {
    "standard": SCENARIOS,
    "lob": LOB_SCENARIOS,
    "all": SCENARIOS + LOB_SCENARIOS,
}
FRANKENSPO = "FrankenSPO"
EFCORE = "EFCore"
DAPPER = "Dapper"
HANDWRITTEN = "HandWritten"

# FrankenSPO may be at most 5 % slower than EF Core. Compared as integers (median * 100 > other * 105) so that
# a ratio of exactly 1.05 is never misjudged by floating-point rounding.
MARGIN_PERCENT = 5


class GateError(Exception):
    """A report is unreadable or incomplete; the gate fails with the message."""


@dataclass
class Case:
    """One scenario class with one parameter set, with the median of each method in nanoseconds."""

    scenario: str
    parameters: str
    medians: dict[str, float] = field(default_factory=dict)

    @property
    def label(self) -> str:
        return f"{self.scenario} ({self.parameters})" if self.parameters else self.scenario

    @property
    def key(self) -> tuple[str, str]:
        return (self.scenario, self.parameters)


@dataclass
class Row:
    case: Case
    first_ratio: float | None
    rerun_ratio: float | None
    decisive: Case | None
    verdict: str  # PASS, FAIL, REFERENCE, or REPORT (report mode, nothing to compare with)
    message: str


def _read_reports(results_dir: str | Path) -> list[tuple[Path, list[dict]]]:
    root = Path(results_dir)
    if not root.is_dir():
        raise GateError(f"results directory '{root}' does not exist")
    files = sorted(root.rglob("*-report*.json"))
    if not files:
        raise GateError(f"no BenchmarkDotNet JSON report (*-report*.json) found under '{root}'")
    reports = []
    for path in files:
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
            benchmarks = data["Benchmarks"]
        except (OSError, ValueError, KeyError, TypeError) as error:
            raise GateError(f"cannot read report '{path.name}': {error}") from error
        reports.append((path, benchmarks))
    return reports


def _median_of(benchmark: dict) -> float | None:
    """The median in nanoseconds, or None when BenchmarkDotNet recorded no statistics (the case crashed or never ran)."""
    statistics = benchmark.get("Statistics")
    if not isinstance(statistics, dict) or statistics.get("Median") is None:
        return None
    return float(statistics["Median"])


def crashed_cases(results_dir: str | Path) -> list[tuple[str, str, str, str]]:
    """(scenario, method, parameters, report file) of every benchmark that has no median in the reports."""
    crashed = []
    for path, benchmarks in _read_reports(results_dir):
        for benchmark in benchmarks:
            try:
                if _median_of(benchmark) is None:
                    crashed.append((benchmark["Type"], benchmark["Method"], benchmark.get("Parameters") or "", path.name))
            except (KeyError, TypeError, ValueError) as error:
                raise GateError(f"report '{path.name}' has a malformed benchmark entry: {error}") from error
    return crashed


def crashed_scenarios(results_dir: str | Path) -> list[str]:
    """The scenario classes with at least one crashed benchmark, without duplicates."""
    return sorted({scenario for scenario, _, _, _ in crashed_cases(results_dir)})


def load_cases(results_dir: str | Path) -> dict[tuple[str, str], Case]:
    """Read every BenchmarkDotNet JSON report under results_dir; a crashed benchmark fails with its name."""
    crashed = crashed_cases(results_dir)
    if crashed:
        lines = [
            f"  {scenario}.{method}" + (f" ({parameters})" if parameters else "") + f" in '{report}'"
            for scenario, method, parameters, report in crashed
        ]
        raise GateError(
            f"{len(crashed)} benchmark(s) crashed and have no result (not a slowdown, nothing was skipped):\n"
            + "\n".join(lines)
            + "\nThe cause is in the BenchmarkDotNet log (<Type>.log and the *.log files beside the reports); "
            "the workflow uploads them as the 'benchmark-results' artifact."
        )

    cases: dict[tuple[str, str], Case] = {}
    for path, benchmarks in _read_reports(results_dir):
        for benchmark in benchmarks:
            try:
                scenario = benchmark["Type"]
                method = benchmark["Method"]
                parameters = benchmark.get("Parameters") or ""
                median = _median_of(benchmark)
            except (KeyError, TypeError, ValueError) as error:
                raise GateError(f"report '{path.name}' has a malformed benchmark entry: {error}") from error
            case = cases.setdefault((scenario, parameters), Case(scenario, parameters))
            case.medians[method] = float(median)
    return cases


def is_slower(frankenspo: float, other: float, percent: int = 0) -> bool:
    """True when frankenspo is more than `percent` % slower than other."""
    return frankenspo * 100 > other * (100 + percent)


def ratio(numerator: float, denominator: float) -> float:
    return numerator / denominator if denominator > 0 else float("inf")


def missing_methods(case: Case) -> list[str]:
    return [m for m in (FRANKENSPO, EFCORE) if m not in case.medians]


def slower_scenarios(cases: dict[tuple[str, str], Case], scenarios: tuple[str, ...] = SCENARIOS) -> list[str]:
    """Scenario classes with at least one case in which FrankenSPO is slower than EF Core (in the order of `scenarios`)."""
    result = []
    for scenario in scenarios:
        for case in cases.values():
            if case.scenario == scenario and not missing_methods(case) and is_slower(
                case.medians[FRANKENSPO], case.medians[EFCORE]
            ):
                result.append(scenario)
                break
    return result


def evaluate(
    first: dict[tuple[str, str], Case],
    rerun: dict[tuple[str, str], Case] | None,
    reference_only: bool = False,
    scenarios: tuple[str, ...] = SCENARIOS,
    report_only: bool = False,
    hand_written_limit: float | None = None,
) -> tuple[list[Row], list[str]]:
    """Judge every case of every scenario. Returns the rows and the problems (a problem fails the gate).

    In report-only mode a case without an EF Core result is a row without a verdict, not a problem.
    """
    rows: list[Row] = []
    problems: list[str] = []

    for scenario in scenarios:
        scenario_cases = sorted((c for c in first.values() if c.scenario == scenario), key=lambda c: c.parameters)
        if not scenario_cases:
            problems.append(f"scenario {scenario} is missing from the benchmark results")
            continue
        for case in scenario_cases:
            absent = missing_methods(case)
            if absent and report_only and absent == [EFCORE]:
                rows.append(Row(case, None, None, case, "REPORT", "no EF Core result in this run"))
                continue
            if absent:
                text = f"{case.label}: method {', '.join(absent)} is missing from the benchmark results"
                problems.append(text)
                rows.append(Row(case, None, None, None, "FAIL", "result missing"))
                continue

            first_ratio = ratio(case.medians[FRANKENSPO], case.medians[EFCORE])
            if not is_slower(case.medians[FRANKENSPO], case.medians[EFCORE]):
                verdict = "REFERENCE" if reference_only else "PASS"
                rows.append(Row(case, first_ratio, None, case, verdict, "not slower than EF Core"))
                continue

            if reference_only:
                again = rerun.get(case.key) if rerun else None
                if again is None or missing_methods(again):
                    rows.append(Row(case, first_ratio, None, case, "REFERENCE", "slower than EF Core in the first run"))
                else:
                    rerun_ratio = ratio(again.medians[FRANKENSPO], again.medians[EFCORE])
                    rows.append(Row(case, first_ratio, rerun_ratio, again, "REFERENCE", "slower in the first run, rerun shown"))
                continue

            again = rerun.get(case.key) if rerun else None
            if again is None or missing_methods(again):
                text = f"{case.label}: slower than EF Core in the first run, but the rerun has no result for it"
                problems.append(text)
                rows.append(Row(case, first_ratio, None, None, "FAIL", "no rerun result"))
                continue

            rerun_ratio = ratio(again.medians[FRANKENSPO], again.medians[EFCORE])
            if is_slower(again.medians[FRANKENSPO], again.medians[EFCORE], MARGIN_PERCENT):
                text = f"{case.label}: {format_percent(rerun_ratio)} slower than EF Core after the rerun (limit {MARGIN_PERCENT} %)"
                problems.append(text)
                rows.append(Row(case, first_ratio, rerun_ratio, again, "FAIL", f"{format_percent(rerun_ratio)} slower after the rerun"))
            else:
                rows.append(Row(case, first_ratio, rerun_ratio, again, "PASS", "within the margin after the rerun"))

    if hand_written_limit is not None:
        for row in rows:
            medians = (row.decisive or row.case).medians
            if HANDWRITTEN in medians and FRANKENSPO in medians and ratio(medians[FRANKENSPO], medians[HANDWRITTEN]) > hand_written_limit:
                problems.append(
                    f"{row.case.label}: {ratio(medians[FRANKENSPO], medians[HANDWRITTEN]):.2f}x the hand-written ADO.NET time "
                    f"(limit {hand_written_limit:g}x)"
                )

    return rows, problems


def format_percent(value: float) -> str:
    return f"{(value - 1) * 100:.1f} %"


def format_time(nanoseconds: float) -> str:
    if nanoseconds >= 1_000_000:
        return f"{nanoseconds / 1_000_000:,.2f} ms"
    if nanoseconds >= 1_000:
        return f"{nanoseconds / 1_000:,.2f} µs"
    return f"{nanoseconds:,.0f} ns"


def format_ratio(value: float | None) -> str:
    return "–" if value is None else f"{value:.3f}"


def render(rows: list[Row], problems: list[str], title: str, note: str, reference_only: bool, report_only: bool = False) -> str:
    lines = [f"## {title}", ""]
    if note:
        lines += [note, ""]
    lines += [
        "Medians from BenchmarkDotNet. A ratio below 1 means FrankenSPO is faster. "
        f"Gate: FrankenSPO/EF Core must not be more than {MARGIN_PERCENT} % above 1 (D-108); "
        "a slower case is rerun once and the rerun decides. Dapper is reported, never gated.",
        "",
        "| Scenario | FrankenSPO | EF Core | FrankenSPO / EF Core | Rerun ratio | Dapper | FrankenSPO / Dapper | FrankenSPO / hand-written | Result |",
        "|---|---:|---:|---:|---:|---:|---:|---:|---|",
    ]
    for row in rows:
        medians = (row.decisive or row.case).medians
        dapper = medians.get(DAPPER)
        fran = medians.get(FRANKENSPO)
        ef = medians.get(EFCORE)
        dapper_ratio = ratio(fran, dapper) if fran is not None and dapper is not None else None
        hand = medians.get(HANDWRITTEN)
        hand_ratio = ratio(fran, hand) if fran is not None and hand is not None else None
        if report_only:
            result = {"PASS": "ahead", "FAIL": "behind", "REFERENCE": "reference", "REPORT": "report"}[row.verdict]
        else:
            result = {"PASS": "✅ pass", "FAIL": "❌ fail", "REFERENCE": "reference", "REPORT": "report"}[row.verdict]
        lines.append(
            f"| {row.case.label} "
            f"| {format_time(fran) if fran is not None else '–'} "
            f"| {format_time(ef) if ef is not None else '–'} "
            f"| {format_ratio(row.first_ratio)} "
            f"| {format_ratio(row.rerun_ratio)} "
            f"| {format_time(dapper) if dapper is not None else '–'} "
            f"| {format_ratio(dapper_ratio)} "
            f"| {format_ratio(hand_ratio)} "
            f"| {result}: {row.message} |"
        )
    lines.append("")
    if reference_only:
        lines.append("Reference only: not gated.")
    elif report_only:
        lines.append("Report only: not gated (D-144); the exit code is 0 whatever the table shows.")
        lines += [f"- {p}" for p in problems]
    elif problems:
        lines.append("**Gate failed.**")
        lines += [f"- {p}" for p in problems]
    else:
        lines.append("**Gate passed.**")
    lines.append("")
    return "\n".join(lines)


def command_slower(args: argparse.Namespace) -> int:
    for scenario in slower_scenarios(load_cases(args.results), SCENARIO_SETS[args.scenarios]):
        print(scenario)
    return 0


def command_crashed(args: argparse.Namespace) -> int:
    for scenario in crashed_scenarios(args.results):
        print(scenario)
    return 0


def command_compare(args: argparse.Namespace) -> int:
    first = load_cases(args.first)
    rerun = None
    if args.rerun and Path(args.rerun).is_dir():
        rerun = load_cases(args.rerun)
    rows, problems = evaluate(
        first, rerun, args.reference_only, SCENARIO_SETS[args.scenarios], args.report_only, args.hand_written_limit
    )
    text = render(rows, problems, args.title, args.note, args.reference_only, args.report_only)
    print(text)
    if args.summary:
        with open(args.summary, "a", encoding="utf-8") as summary:
            summary.write(text + "\n")
    return 0 if args.reference_only or args.report_only or not problems else 1


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)

    slower = sub.add_parser("slower", help="list scenario classes in which FrankenSPO is slower than EF Core")
    slower.add_argument("results")
    slower.add_argument("--scenarios", choices=sorted(SCENARIO_SETS), default="standard")
    slower.set_defaults(handler=command_slower)

    crashed = sub.add_parser("crashed", help="list scenario classes with a benchmark that crashed (no median)")
    crashed.add_argument("results")
    crashed.set_defaults(handler=command_crashed)

    compare = sub.add_parser("compare", help="compare medians, write the ratio table, fail on a real slowdown")
    compare.add_argument("--first", required=True, help="directory with the first run's JSON reports")
    compare.add_argument("--rerun", help="directory with the rerun's JSON reports (may not exist when nothing was rerun)")
    compare.add_argument("--summary", help="file to append the Markdown table to, e.g. $GITHUB_STEP_SUMMARY")
    compare.add_argument("--reference-only", action="store_true", help="write the table without a verdict; exit 0")
    compare.add_argument("--report-only", action="store_true", help="write the table with the verdicts but never fail; exit 0 (PostgreSQL, D-144)")
    compare.add_argument("--scenarios", choices=sorted(SCENARIO_SETS), default="standard", help="the scenario classes to judge")
    compare.add_argument("--hand-written-limit", type=float, help="fail a gated run above this FrankenSPO / HandWritten ratio (2 for D-105 (7))")
    compare.add_argument("--title", default="EF Core speed gate")
    compare.add_argument("--note", default="")
    compare.set_defaults(handler=command_compare)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        return args.handler(args)
    except GateError as error:
        message = f"Gate failed: {error}"
        print(message, file=sys.stderr)
        summary = getattr(args, "summary", None)
        if summary:
            with open(summary, "a", encoding="utf-8") as handle:
                handle.write(f"## {getattr(args, 'title', 'EF Core speed gate')}\n\n**{message}**\n")
        return 1


if __name__ == "__main__":
    sys.exit(main())
