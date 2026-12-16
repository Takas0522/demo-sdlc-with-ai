"""Build the formal model, audit proofs and check the C# conformance vectors."""

import argparse
import json
from pathlib import Path
import subprocess
import sys

from formal_report import FormalReport


ROOT = Path(__file__).resolve().parents[2]
FORMAL = ROOT / "formal"


def check_imports(directory, audit_output):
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
    records = [
        line.removeprefix("SAAS_MODULES=")
        for line in audit_output.splitlines()
        if line.startswith("SAAS_MODULES=")
    ]
    if len(records) != 1:
        raise ValueError("Expected one module inventory from the Lean axiom audit.")
    modules = json.loads(records[0])
    if not isinstance(modules, list) or not all(isinstance(module, str) for module in modules):
        raise ValueError("Invalid module inventory from the Lean axiom audit.")
    imports = {module for module in modules if module.startswith("Saas.")}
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
    with FormalReport("lean-spec", ["lean-build", "axiom-audit", "model-imports", "conformance-vectors"]) as report:
        with report.case("lean-build"):
            print(run("lake", "build"), end="")
        with report.case("axiom-audit"):
            audit_output = run("lake", "env", "lean", "-DwarningAsError=true", "Audit.lean")
            print(audit_output, end="")
        with report.case("model-imports"):
            check_imports(FORMAL, audit_output)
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
