"""Verify that deliberately broken models fail, using disposable project copies."""

from pathlib import Path
import shutil
import subprocess
import tempfile

from formal_check import FORMAL
from formal_report import FormalReport


def command(directory, *arguments):
    return subprocess.run(
        arguments, cwd=directory, stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT, encoding="utf-8", check=False,
    )


def check_mutation(name, source, before, after, diagnostic, audit=False):
    with tempfile.TemporaryDirectory(prefix="saas-lean-negative-") as temporary:
        project = Path(temporary) / "formal"
        shutil.copytree(FORMAL, project, ignore=shutil.ignore_patterns(".lake"))
        path = project / source
        text = path.read_text(encoding="utf-8")
        if text.count(before) != 1:
            raise ValueError(f"{name}: mutation target must occur exactly once")
        path.write_text(text.replace(before, after), encoding="utf-8")
        result = command(project, "lake", "build", "Saas")
        if audit:
            if result.returncode:
                raise RuntimeError(f"{name}: build unexpectedly failed:\n{result.stdout}")
            result = command(project, "lake", "env", "lean", "-DwarningAsError=true", "Audit.lean")
        if result.returncode == 0 or diagnostic not in result.stdout:
            raise RuntimeError(f"{name}: expected rejection ({diagnostic}):\n{result.stdout}")
        print(f"Rejected: {name}")


def main():
    with FormalReport("lean-negative", ["rounding", "duplicate-activation", "unfinished-proof", "custom-axiom"]) as report:
        with report.case("rounding"):
            check_mutation(
                "incorrect line rounding", "Saas/Billing.lean",
                "(price.baseCents + variableCents price quantity) / 100",
                "(price.baseCents + variableCents price quantity) / 101",
                "omega could not prove",
            )
        with report.case("duplicate-activation"):
            check_mutation(
                "duplicate activation on retry", "Saas/Lifecycle.lean",
                "if s.contracts ≠ [] then .ok s",
                "if s.contracts ≠ [] then .ok { s with contracts := 1 :: s.contracts }",
                "unsolved goals",
            )
        with report.case("unfinished-proof"):
            check_mutation(
                "unfinished proof", "Saas/Billing.lean",
                "theorem empty_invoice : total [] = 0 := by decide",
                "theorem empty_invoice : total [] = 0 := by sorry",
                "declaration uses 'sorry'",
            )
        with report.case("custom-axiom"):
            check_mutation(
                "custom axiom outside the project namespace", "Saas/Billing.lean",
                "end Saas.Billing",
                "end Saas.Billing\nnamespace ExternalEscape\naxiom fake : False\n"
                "theorem invalid : False := fake\nend ExternalEscape",
                "Unapproved axiom ExternalEscape.fake", audit=True,
            )


if __name__ == "__main__":
    main()
