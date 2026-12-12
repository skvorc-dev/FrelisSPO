"""Unit tests for gate_compare.py (D-108). Run: python3 -m unittest discover -s benchmarks/tools -p 'test_gate_compare.py'"""

import io
import json
import re
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

import gate_compare as gate

DEFAULT_MEDIANS = {gate.FRANKENSPO: 100.0, gate.EFCORE: 200.0, gate.DAPPER: 80.0}


def benchmark(scenario, method, median, parameters=""):
    return {
        "Type": scenario,
        "Method": method,
        "Parameters": parameters,
        "Statistics": {"Median": median},
    }


def write_report(directory, overrides=None, drop=None, only=None):
    """Write one fixture JSON per scenario class. overrides: {scenario: {method: median}}; drop: {(scenario, method)}."""
    overrides = overrides or {}
    drop = drop or set()
    for scenario in gate.SCENARIOS:
        if only is not None and scenario not in only:
            continue
        parameter_sets = ["Count=1", "Count=1000"] if scenario == "InsertBenchmarks" else [""]
        entries = []
        for parameters in parameter_sets:
            medians = dict(DEFAULT_MEDIANS)
            medians.update(overrides.get(scenario, {}))
            for method, median in medians.items():
                if (scenario, method) not in drop:
                    entries.append(benchmark(scenario, method, median, parameters))
        path = Path(directory) / "results" / f"Frelis.SPO.Benchmarks.{scenario}-report-full.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({"Title": scenario, "Benchmarks": entries}), encoding="utf-8")


class GateCompareTests(unittest.TestCase):
    def setUp(self):
        self._temp = tempfile.TemporaryDirectory()
        self.addCleanup(self._temp.cleanup)
        self.first = Path(self._temp.name) / "first"
        self.rerun = Path(self._temp.name) / "rerun"
        self.summary = Path(self._temp.name) / "summary.md"

    def run_gate(self, *extra):
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            code = gate.main(["compare", "--first", str(self.first), "--summary", str(self.summary), *extra])
        return code, out.getvalue(), err.getvalue()

    def test_faster_than_ef_core_passes_without_rerun(self):
        write_report(self.first)
        code, out, _ = self.run_gate()
        self.assertEqual(0, code)
        self.assertIn("Gate passed", out)
        self.assertEqual([], gate.slower_scenarios(gate.load_cases(self.first)))

    def test_forced_slower_scenario_fails_after_the_rerun(self):
        slow = {"QueryFilterBenchmarks": {gate.FRANKENSPO: 300.0}}  # 50 % slower than EF Core (200)
        write_report(self.first, slow)
        write_report(self.rerun, slow, only={"QueryFilterBenchmarks"})
        self.assertEqual(["QueryFilterBenchmarks"], gate.slower_scenarios(gate.load_cases(self.first)))

        code, out, _ = self.run_gate("--rerun", str(self.rerun))

        self.assertEqual(1, code)
        self.assertIn("Gate failed", out)
        self.assertIn("QueryFilterBenchmarks", out)
        self.assertIn("50.0 % slower than EF Core after the rerun", out)
        self.assertIn("❌ fail", self.summary.read_text(encoding="utf-8"))

    def test_slower_but_within_the_margin_passes(self):
        within = {"GetByKeyBenchmarks": {gate.FRANKENSPO: 209.0}}  # 4.5 % slower than EF Core (200)
        write_report(self.first, within)
        write_report(self.rerun, within, only={"GetByKeyBenchmarks"})
        self.assertEqual(["GetByKeyBenchmarks"], gate.slower_scenarios(gate.load_cases(self.first)))

        code, out, _ = self.run_gate("--rerun", str(self.rerun))

        self.assertEqual(0, code)
        self.assertIn("within the margin after the rerun", out)

    def test_exactly_five_percent_slower_passes_and_just_above_fails(self):
        at_limit = {"UpdateBenchmarks": {gate.FRANKENSPO: 210.0}}  # exactly 5 %
        write_report(self.first, at_limit)
        write_report(self.rerun, at_limit, only={"UpdateBenchmarks"})
        self.assertEqual(0, self.run_gate("--rerun", str(self.rerun))[0])

        above = {"UpdateBenchmarks": {gate.FRANKENSPO: 210.1}}
        write_report(self.first, above)
        write_report(self.rerun, above, only={"UpdateBenchmarks"})
        self.assertEqual(1, self.run_gate("--rerun", str(self.rerun))[0])

    def test_slower_first_but_passes_on_rerun_passes(self):
        write_report(self.first, {"ProjectionBenchmarks": {gate.FRANKENSPO: 300.0}})
        write_report(self.rerun, {"ProjectionBenchmarks": {gate.FRANKENSPO: 150.0}}, only={"ProjectionBenchmarks"})

        code, out, _ = self.run_gate("--rerun", str(self.rerun))

        self.assertEqual(0, code)
        self.assertIn("Gate passed", out)

    def test_fast_first_slow_rerun_is_not_judged_by_the_rerun(self):
        # Only a case that was slower in the first run is rerun; a fast first run stands.
        write_report(self.first)
        write_report(self.rerun, {"UpdateBenchmarks": {gate.FRANKENSPO: 900.0}}, only={"UpdateBenchmarks"})

        self.assertEqual(0, self.run_gate("--rerun", str(self.rerun))[0])

    def test_slower_in_first_run_without_rerun_result_fails(self):
        write_report(self.first, {"InsertBenchmarks": {gate.FRANKENSPO: 300.0}})

        code, out, _ = self.run_gate()  # no --rerun directory

        self.assertEqual(1, code)
        self.assertIn("the rerun has no result for it", out)

    def test_missing_scenario_fails_with_a_clear_message(self):
        write_report(self.first, only=set(gate.SCENARIOS) - {"ProjectionBenchmarks"})

        code, out, _ = self.run_gate()

        self.assertEqual(1, code)
        self.assertIn("scenario ProjectionBenchmarks is missing from the benchmark results", out)

    def test_missing_method_fails_with_a_clear_message(self):
        write_report(self.first, drop={("GetByKeyBenchmarks", gate.EFCORE)})

        code, out, _ = self.run_gate()

        self.assertEqual(1, code)
        self.assertIn("GetByKeyBenchmarks: method EFCore is missing from the benchmark results", out)

    def test_missing_dapper_is_reported_but_never_fails(self):
        write_report(self.first, drop={("GetByKeyBenchmarks", gate.DAPPER)})

        code, _, _ = self.run_gate()

        self.assertEqual(0, code)

    def test_dapper_faster_than_frankenspo_never_fails(self):
        write_report(self.first, {"QueryFilterBenchmarks": {gate.DAPPER: 1.0}})

        code, out, _ = self.run_gate()

        self.assertEqual(0, code)
        self.assertIn("Dapper", out)

    def test_every_parameter_set_of_a_scenario_is_gated(self):
        # InsertBenchmarks has Count=1 and Count=1000; only the second is slower.
        write_report(self.first)
        report = self.first / "results" / "Frelis.SPO.Benchmarks.InsertBenchmarks-report-full.json"
        data = json.loads(report.read_text(encoding="utf-8"))
        for entry in data["Benchmarks"]:
            if entry["Parameters"] == "Count=1000" and entry["Method"] == gate.FRANKENSPO:
                entry["Statistics"]["Median"] = 500.0
        report.write_text(json.dumps(data), encoding="utf-8")
        shutil_copy = self.rerun / "results"
        shutil_copy.mkdir(parents=True)
        (shutil_copy / report.name).write_text(json.dumps(data), encoding="utf-8")

        code, out, _ = self.run_gate("--rerun", str(self.rerun))

        self.assertEqual(1, code)
        self.assertIn("InsertBenchmarks (Count=1000)", out)

    def test_summary_table_lists_all_five_scenarios_with_both_ratios(self):
        write_report(self.first)

        self.run_gate()
        summary = self.summary.read_text(encoding="utf-8")

        for scenario in gate.SCENARIOS:
            self.assertIn(scenario, summary)
        self.assertIn("FrankenSPO / EF Core", summary)
        self.assertIn("FrankenSPO / Dapper", summary)
        self.assertIn("0.500", summary)  # 100 / 200
        self.assertIn("1.250", summary)  # 100 / 80

    def test_reference_only_never_fails_and_has_no_verdict(self):
        write_report(self.first, {"QueryFilterBenchmarks": {gate.FRANKENSPO: 900.0}})

        code, out, _ = self.run_gate("--reference-only", "--title", "Baseline")

        self.assertEqual(0, code)
        self.assertIn("Reference only", out)
        self.assertNotIn("Gate failed", out)

    def test_reference_only_shows_the_rerun_without_judging_it(self):
        slow = {"QueryFilterBenchmarks": {gate.FRANKENSPO: 300.0}}
        write_report(self.first, slow)
        write_report(self.rerun, slow, only={"QueryFilterBenchmarks"})

        code, out, _ = self.run_gate("--reference-only", "--rerun", str(self.rerun))

        self.assertEqual(0, code)
        self.assertIn("slower in the first run, rerun shown", out)
        self.assertIn("1.500", out)

    def test_a_crashed_benchmark_fails_naming_the_case_and_the_log(self):
        write_report(self.first)
        path = self.first / "results" / "Frelis.SPO.Benchmarks.GetByKeyBenchmarks-report-full.json"
        data = json.loads(path.read_text(encoding="utf-8"))
        data["Benchmarks"][1]["Statistics"] = None
        path.write_text(json.dumps(data), encoding="utf-8")
        code, _, err = self.run_gate()
        self.assertEqual(1, code)
        self.assertIn("GetByKeyBenchmarks.EFCore", err)
        self.assertIn("crashed", err)
        self.assertIn("BenchmarkDotNet log", err)
        self.assertNotIn("without a median", err)
        self.assertIn("GetByKeyBenchmarks.EFCore", self.summary.read_text(encoding="utf-8"))

    def test_the_crashed_command_lists_the_scenario_classes_with_a_crash(self):
        write_report(self.first)
        self.assertEqual([], gate.crashed_scenarios(self.first))
        path = self.first / "results" / "Frelis.SPO.Benchmarks.UpdateBenchmarks-report-full.json"
        data = json.loads(path.read_text(encoding="utf-8"))
        for entry in data["Benchmarks"]:
            entry.pop("Statistics")
        path.write_text(json.dumps(data), encoding="utf-8")
        out = io.StringIO()
        with redirect_stdout(out):
            self.assertEqual(0, gate.main(["crashed", str(self.first)]))
        self.assertEqual("UpdateBenchmarks\n", out.getvalue())

    def test_unreadable_results_fail_with_a_clear_message(self):
        code, _, err = self.run_gate()  # first directory does not exist
        self.assertEqual(1, code)
        self.assertIn("does not exist", err)

        self.first.mkdir()
        code, _, err = self.run_gate()
        self.assertEqual(1, code)
        self.assertIn("no BenchmarkDotNet JSON report", err)

        (self.first / "bad-report-full.json").write_text("{not json", encoding="utf-8")
        code, _, err = self.run_gate()
        self.assertEqual(1, code)
        self.assertIn("cannot read report", err)


LOB_MODES = ("Mode=Plain&Provider=Sqlite", "Mode=Company&Provider=Sqlite", "Mode=Secured&Provider=Sqlite")
LOB_MEDIANS = {gate.FRANKENSPO: 100.0, gate.EFCORE: 200.0, gate.DAPPER: 80.0}


def write_lob_report(directory, overrides=None, drop=None, only=None, provider="Sqlite", hand_written=150.0):
    """One fixture JSON per line-of-business class, one case per mode; overrides: {(scenario, mode): {method: median}}."""
    overrides = overrides or {}
    drop = drop or set()
    for scenario in gate.LOB_SCENARIOS:
        if only is not None and scenario not in only:
            continue
        entries = []
        for mode in LOB_MODES:
            parameters = mode.replace("Sqlite", provider)
            medians = dict(LOB_MEDIANS)
            if scenario == "LobGetByKeyBenchmarks":
                medians[gate.HANDWRITTEN] = hand_written
            medians.update(overrides.get((scenario, mode), {}))
            for method, median in medians.items():
                if (scenario, method) not in drop:
                    entries.append(benchmark(scenario, method, median, parameters))
        path = Path(directory) / "results" / f"Frelis.SPO.Benchmarks.{scenario}-report-full.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({"Title": scenario, "Benchmarks": entries}), encoding="utf-8")


class LineOfBusinessGateTests(unittest.TestCase):
    def setUp(self):
        self._temp = tempfile.TemporaryDirectory()
        self.addCleanup(self._temp.cleanup)
        self.first = Path(self._temp.name) / "first"
        self.rerun = Path(self._temp.name) / "rerun"
        self.summary = Path(self._temp.name) / "summary.md"

    def run_gate(self, *extra):
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            code = gate.main(["compare", "--first", str(self.first), "--summary", str(self.summary), *extra])
        return code, out.getvalue(), err.getvalue()

    def test_the_scenario_names_are_the_benchmark_classes(self):
        sources = Path(__file__).resolve().parent.parent / "Frelis.SPO.Benchmarks"
        found = set()
        for path in sources.glob("*.cs"):
            found.update(re.findall(r"public class (\w+) : LobBenchmarkBase", path.read_text(encoding="utf-8")))
        self.assertEqual(set(gate.LOB_SCENARIOS), found)

    def test_every_mode_of_every_line_of_business_scenario_is_judged(self):
        write_lob_report(self.first)

        code, out, _ = self.run_gate("--scenarios", "lob")

        self.assertEqual(0, code)
        self.assertIn("Gate passed", out)
        for scenario in gate.LOB_SCENARIOS:
            for mode in LOB_MODES:
                self.assertIn(f"{scenario} ({mode})", out)

    def test_the_default_gate_ignores_the_line_of_business_scenarios(self):
        write_report(self.first)
        write_lob_report(self.first, {("LobPageBenchmarks", LOB_MODES[1]): {gate.FRANKENSPO: 900.0}})

        code, out, _ = self.run_gate()

        self.assertEqual(0, code)
        self.assertNotIn("LobPageBenchmarks", out)

    def test_a_slower_mode_fails_the_gated_line_of_business_run_after_the_rerun(self):
        slow = {("LobListBenchmarks", LOB_MODES[2]): {gate.FRANKENSPO: 300.0}}
        write_lob_report(self.first, slow)
        write_lob_report(self.rerun, slow, only={"LobListBenchmarks"})
        self.assertEqual(["LobListBenchmarks"], gate.slower_scenarios(gate.load_cases(self.first), gate.LOB_SCENARIOS))

        code, out, _ = self.run_gate("--scenarios", "lob", "--rerun", str(self.rerun))

        self.assertEqual(1, code)
        self.assertIn("LobListBenchmarks (Mode=Secured&Provider=Sqlite): 50.0 % slower than EF Core after the rerun", out)

    def test_the_all_set_judges_both_kinds_of_scenario(self):
        write_report(self.first)
        write_lob_report(self.first)

        code, out, _ = self.run_gate("--scenarios", "all")

        self.assertEqual(0, code)
        self.assertIn("InsertBenchmarks", out)
        self.assertIn("LobCommitTenBenchmarks", out)

    def test_report_only_never_fails_and_still_names_who_is_behind(self):
        slow = {("LobPageBenchmarks", LOB_MODES[1]): {gate.FRANKENSPO: 900.0}}
        write_lob_report(self.first, slow)

        code, out, _ = self.run_gate("--scenarios", "lob", "--report-only")

        self.assertEqual(0, code)
        self.assertIn("Report only", out)
        self.assertIn("behind", out)
        self.assertIn("ahead", out)
        self.assertNotIn("Gate failed", out)

    def test_report_only_takes_a_postgresql_run_without_ef_core(self):
        write_lob_report(self.first, drop={(scenario, gate.EFCORE) for scenario in gate.LOB_SCENARIOS}, provider="PostgreSql")

        code, out, _ = self.run_gate("--scenarios", "lob", "--report-only")

        self.assertEqual(0, code)
        self.assertIn("no EF Core result in this run", out)
        self.assertIn("LobGetByKeyBenchmarks (Mode=Plain&Provider=PostgreSql)", out)

    def test_report_only_with_a_missing_scenario_lists_it_and_exits_zero(self):
        write_lob_report(self.first, only=set(gate.LOB_SCENARIOS) - {"LobIncludeBenchmarks"})

        code, out, _ = self.run_gate("--scenarios", "lob", "--report-only")

        self.assertEqual(0, code)
        self.assertIn("scenario LobIncludeBenchmarks is missing from the benchmark results", out)

    def test_the_same_run_gated_fails_for_the_missing_ef_core_result(self):
        write_lob_report(self.first, drop={("LobListBenchmarks", gate.EFCORE)})

        code, out, _ = self.run_gate("--scenarios", "lob")

        self.assertEqual(1, code)
        self.assertIn("method EFCore is missing from the benchmark results", out)

    def test_the_hand_written_ratio_is_shown_and_not_gated_by_default(self):
        write_lob_report(self.first, hand_written=20.0)  # FrankenSPO 100 is 5x the hand-written 20

        code, out, _ = self.run_gate("--scenarios", "lob")

        self.assertEqual(0, code)
        self.assertIn("FrankenSPO / hand-written", out)
        self.assertIn("5.000", out)

    def test_the_hand_written_limit_fails_a_case_above_it_and_passes_the_limit_itself(self):
        write_lob_report(self.first, hand_written=50.0)  # exactly 2x
        self.assertEqual(0, self.run_gate("--scenarios", "lob", "--hand-written-limit", "2")[0])

        write_lob_report(self.first, hand_written=49.0)  # just above 2x
        code, out, _ = self.run_gate("--scenarios", "lob", "--hand-written-limit", "2")

        self.assertEqual(1, code)
        self.assertIn("the hand-written ADO.NET time (limit 2x)", out)

    def test_the_hand_written_limit_is_only_a_note_in_report_only_mode(self):
        write_lob_report(self.first, hand_written=10.0)

        code, out, _ = self.run_gate("--scenarios", "lob", "--hand-written-limit", "2", "--report-only")

        self.assertEqual(0, code)
        self.assertIn("the hand-written ADO.NET time", out)


if __name__ == "__main__":
    unittest.main()
