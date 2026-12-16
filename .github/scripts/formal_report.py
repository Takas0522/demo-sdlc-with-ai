"""Small JUnit report for formal verification stages, not a count of theorems."""

from contextlib import contextmanager
import os
from pathlib import Path
from time import perf_counter
from xml.etree import ElementTree


class FormalReport:
    def __init__(self, suite, names, directory=None):
        location = directory if directory is not None else os.environ.get("RUNNER_TEMP")
        self.path = Path(location) / f"{suite}.xml" if location else None
        self.suite = suite
        self.results = {name: {"outcome": "skipped", "duration": 0.0} for name in names}

    def __enter__(self):
        return self

    @contextmanager
    def case(self, name):
        result = self.results[name]
        start = perf_counter()
        try:
            yield
        except Exception as error:
            result.update(outcome="failure", message=str(error))
            raise
        else:
            result["outcome"] = "success"
        finally:
            result["duration"] = perf_counter() - start

    def __exit__(self, *_):
        if self.path is None:
            return
        root = ElementTree.Element("testsuite", {
            "name": self.suite,
            "tests": str(len(self.results)),
            "failures": str(sum(item["outcome"] == "failure" for item in self.results.values())),
            "skipped": str(sum(item["outcome"] == "skipped" for item in self.results.values())),
            "time": str(sum(item["duration"] for item in self.results.values())),
        })
        for name, result in self.results.items():
            case = ElementTree.SubElement(root, "testcase", {
                "name": name, "classname": self.suite, "time": str(result["duration"]),
            })
            if result["outcome"] == "failure":
                ElementTree.SubElement(case, "failure", {"message": result["message"]})
            elif result["outcome"] == "skipped":
                ElementTree.SubElement(case, "skipped", {"message": "Not executed after an earlier failure."})
        ElementTree.ElementTree(root).write(self.path, encoding="utf-8", xml_declaration=True)
