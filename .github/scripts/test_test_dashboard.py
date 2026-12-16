import importlib.util
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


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
            "APP_TESTS": json.dumps({key: value for key, value in self.results.items() if key != "smoke"}),
            "SMOKE_TESTS": json.dumps({"smoke": self.results["smoke"]}),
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
        self.env["APP_TESTS"] = json.dumps({key: value for key, value in self.results.items() if key != "smoke"})
        with patch.dict(os.environ, self.env), self.assertRaises(ValueError):
            dashboard.save_state(self.state)
        self.assertEqual(self.state.read_text(), original)
        self.results["web-unit"] = result(5)
        self.results["web-unit"]["outcome"] = "failure"
        self.env["APP_TESTS"] = json.dumps({key: value for key, value in self.results.items() if key != "smoke"})
        with patch.dict(os.environ, self.env), self.assertRaises(ValueError):
            dashboard.save_state(self.state)
        self.assertEqual(self.state.read_text(), original)


if __name__ == "__main__":
    unittest.main()
