import importlib.util
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from formal_report import FormalReport


spec = importlib.util.spec_from_file_location("dashboard", Path(__file__).with_name("test-dashboard.py"))
dashboard = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dashboard)


def result(passed, failed=0, skipped=0):
    return {"outcome": "success", "passed": passed, "failed": failed, "skipped": skipped, "duration": 1.0}


class DashboardTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.directory = Path(self.temporary.name)
        self.state = self.directory / "state.json"
        self.results = {key: result(5) for key in dashboard.SUITES}
        self.env = {
            "APP_TESTS": json.dumps({key: self.results[key] for key in dashboard.GROUPS["app"]}),
            "SMOKE_TESTS": json.dumps({"smoke": self.results["smoke"]}),
            "FORMAL_TESTS": json.dumps({key: self.results[key] for key in dashboard.GROUPS["formal"]}),
            "BASELINE_FILE": str(self.state),
            "GITHUB_SHA": "a" * 40,
            "PR_HEAD_SHA": "b" * 40,
            "GITHUB_SERVER_URL": "https://github.com",
            "GITHUB_REPOSITORY": "example/demo",
            "GITHUB_RUN_ID": "1",
        }

    def render(self):
        with patch.dict(os.environ, self.env):
            dashboard.render(self.directory)
        return (self.directory / "ci-test-dashboard.html").read_text(encoding="utf-8")

    def test_comparison_includes_increases_decreases_and_unchanged(self):
        previous = {key: {"passed": 5, "failed": 0, "skipped": 0} for key in dashboard.SUITES}
        previous["web-unit"]["passed"] = 3
        previous["api-unit"]["passed"] = 8
        self.state.write_text(json.dumps({"schema": 1, "commit": "old", "suites": previous}))
        html = self.render()
        self.assertIn("+2 件", html)
        self.assertIn("−3 件", html)
        self.assertIn("±0 件", html)
        self.assertIn("old", html)

    def test_missing_or_invalid_state_and_missing_results_are_not_zero(self):
        self.state.write_text("{bad")
        self.env["APP_TESTS"] = "{}"
        html = self.render()
        self.assertIn("比較なし", html)
        self.assertIn("結果データなし", html)
        self.assertNotIn('data-current="0"', html)

    def test_save_only_complete_successful_counts(self):
        with patch.dict(os.environ, self.env):
            dashboard.save_state(self.state)
        state = json.loads(self.state.read_text())
        self.assertEqual(state["commit"], "a" * 40)
        self.assertEqual(state["suites"]["web-unit"], {"passed": 5, "failed": 0, "skipped": 0})
        original = self.state.read_text()
        self.env["APP_TESTS"] = json.dumps({"web-unit": result(5)})
        with patch.dict(os.environ, self.env), self.assertRaises(ValueError):
            dashboard.save_state(self.state)
        self.assertEqual(self.state.read_text(), original)
        self.results["web-unit"] = result(5, failed=1)
        self.env["APP_TESTS"] = json.dumps({key: self.results[key] for key in dashboard.GROUPS["app"]})
        with patch.dict(os.environ, self.env), self.assertRaises(ValueError):
            dashboard.save_state(self.state)
        self.assertEqual(self.state.read_text(), original)
        self.results["web-unit"] = result(5)
        self.results["web-unit"]["outcome"] = "failure"
        self.env["APP_TESTS"] = json.dumps({key: self.results[key] for key in dashboard.GROUPS["app"]})
        with patch.dict(os.environ, self.env), self.assertRaises(ValueError):
            dashboard.save_state(self.state)
        self.assertEqual(self.state.read_text(), original)

    def test_formal_rows_are_merged_and_chart_fits_all_suites(self):
        html = self.render()
        for key in dashboard.GROUPS["formal"]:
            self.assertIn(dashboard.SUITES[key][0], html)
        self.assertIn(f'height="{len(dashboard.SUITES) * 52 + 12}"', html)
        self.assertIn("定理・宣言数ではありません", html)
        self.assertIn("重複計上しません", html)

    def test_partial_lean_failure_reports_failure_and_remaining_stages_as_skipped(self):
        with self.assertRaisesRegex(ValueError, "broken proof"):
            with FormalReport("lean-spec", ["imports", "build", "audit", "vectors"], self.directory) as report:
                with report.case("imports"):
                    pass
                with report.case("build"):
                    raise ValueError("broken proof")
        counts = dashboard.metrics(self.directory / "lean-spec.xml")
        self.assertEqual({key: counts[key] for key in dashboard.COUNTS},
                         {"passed": 1, "failed": 1, "skipped": 2})
        output = self.directory / "outputs"
        with patch.dict(os.environ, {
            "GITHUB_OUTPUT": str(output), "LEAN_SPEC_OUTCOME": "failure",
            "LEAN_NEGATIVE_OUTCOME": "skipped", "LEAN_CONFORMANCE_OUTCOME": "skipped",
        }):
            dashboard.collect(self.directory, "formal")
        collected = json.loads(output.read_text(encoding="utf-8").removeprefix("tests="))
        self.assertEqual(set(dashboard.GROUPS["formal"]), set(collected))
        self.assertEqual("failure", collected["lean-spec"]["outcome"])
        self.assertEqual(1, collected["lean-spec"]["failed"])
        self.assertEqual({"outcome": "skipped"}, collected["lean-conformance"])

    def test_missing_formal_results_cannot_update_successful_state(self):
        self.env["FORMAL_TESTS"] = "{}"
        with patch.dict(os.environ, self.env), self.assertRaises(ValueError):
            dashboard.save_state(self.state)
        self.assertFalse(self.state.exists())
        html = self.render()
        self.assertIn("Lean 仕様・証明・シナリオ検査", html)
        self.assertIn("不明", html)

    def test_failed_lean_results_do_not_overwrite_successful_baseline(self):
        with patch.dict(os.environ, self.env):
            dashboard.save_state(self.state)
        original = self.state.read_text(encoding="utf-8")
        self.results["lean-spec"] = {**result(1, failed=1, skipped=2), "outcome": "failure"}
        self.env["FORMAL_TESTS"] = json.dumps({key: self.results[key] for key in dashboard.GROUPS["formal"]})
        with patch.dict(os.environ, self.env), self.assertRaises(ValueError):
            dashboard.save_state(self.state)
        self.assertEqual(original, self.state.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
