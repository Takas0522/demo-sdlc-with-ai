"""Build the formal model, audit proofs and check the C# conformance vectors."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

from formal_report import FormalReport


ROOT = Path(__file__).resolve().parents[2]
FORMAL = ROOT / "formal"


def check_imports(directory):
    sources = {
        ".".join(path.relative_to(directory).with_suffix("").parts)
        for path in directory.rglob("*.lean")
        if ".lake" not in path.relative_to(directory).parts
        and path.relative_to(directory) not in {
            Path("lakefile.lean"), Path("Saas.lean"), Path("Main.lean"), Path("Audit.lean"),
        }
    }
    if any(not module.startswith("Saas.") for module in sources):
        raise ValueError("Model modules must be under formal/Saas so the axiom audit includes them.")
    imports = set(re.findall(
        r"^import\s+(\S+)\s*$",
        (directory / "Saas.lean").read_text(encoding="utf-8"),
        re.MULTILINE,
    ))
    if sources != imports:
        raise ValueError(f"Saas.lean must import every model module: missing={sources - imports}, extra={imports - sources}")


def run(*arguments):
    result = subprocess.run(
        arguments, cwd=FORMAL, check=False, encoding="utf-8",
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
    )
    if result.returncode:
        print(result.stdout, file=sys.stderr, end="")
        raise subprocess.CalledProcessError(result.returncode, arguments)
    return result.stdout


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write-vectors", action="store_true", help="Regenerate the reviewed conformance fixture.")
    args = parser.parse_args()
    with FormalReport("lean-spec", ["model-imports", "lean-build", "axiom-audit", "conformance-vectors"]) as report:
        with report.case("model-imports"):
            check_imports(FORMAL)
        with report.case("lean-build"):
            print(run("lake", "build"), end="")
        with report.case("axiom-audit"):
            print(run("lake", "env", "lean", "-DwarningAsError=true", "Audit.lean"), end="")
        with report.case("conformance-vectors"):
            generated = json.loads(run("lake", "exe", "conformance"))
            fixture = FORMAL / "conformance.json"
            if args.write_vectors:
                fixture.write_text(json.dumps(generated, indent=2) + "\n", encoding="utf-8")
            elif json.loads(fixture.read_text(encoding="utf-8")) != generated:
                raise ValueError("Lean vectors changed. Review the specification and run formal_check.py --write-vectors.")
    print(f"Lean proofs and {len(generated['cases'])} billing conformance cases checked.")


if __name__ == "__main__":
    main()
