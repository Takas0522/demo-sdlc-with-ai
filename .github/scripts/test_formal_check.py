import json
import tempfile
from pathlib import Path
import shutil
import subprocess
import unittest

from formal_check import FORMAL, check_imports


def inventory(*modules):
    return "SAAS_MODULES=" + json.dumps(["Init", "Saas", *modules]) + "\n"


class FormalImportsTests(unittest.TestCase):
    def test_unimported_proof_cannot_be_silently_excluded(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Saas").mkdir()
            (root / "Saas" / "Rules.lean").write_text("", encoding="utf-8")
            (root / "Saas.lean").write_text("", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Saas.Rules"):
                check_imports(root, inventory())
            (root / "Saas.lean").write_text("import Saas.Rules\n", encoding="utf-8")
            check_imports(root, inventory("Saas.Rules"))

    def test_deleted_module_is_not_accepted(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Saas.lean").write_text("import Saas.Missing\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Saas.Missing"):
                check_imports(root, inventory("Saas.Missing"))

    def test_nested_entrypoint_names_are_still_model_modules(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Saas").mkdir()
            (root / "Saas" / "Main.lean").write_text("", encoding="utf-8")
            (root / "Saas.lean").write_text("", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Saas.Main"):
                check_imports(root, inventory())

    def test_modules_cannot_escape_the_audited_module_tree(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "External.lean").write_text("", encoding="utf-8")
            (root / "Saas.lean").write_text("import External\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "formal/Saas"):
                check_imports(root, inventory("External"))

    def test_transitive_imports_are_covered_by_the_audited_environment(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Saas").mkdir()
            (root / "Saas" / "Rules.lean").write_text("import Saas.Nested\n", encoding="utf-8")
            (root / "Saas" / "Nested.lean").write_text("", encoding="utf-8")
            (root / "Saas.lean").write_text("import Saas.Rules\n", encoding="utf-8")
            check_imports(root, inventory("Saas.Rules", "Saas.Nested"))

    def test_missing_or_ambiguous_audit_inventory_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            for output in ["Audited 42 Saas declarations\n", inventory() * 2]:
                with self.subTest(output=output), self.assertRaisesRegex(ValueError, "one module inventory"):
                    check_imports(root, output)

    def test_invalid_audit_inventory_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            for modules in [{}, [42]]:
                with self.subTest(modules=modules), self.assertRaisesRegex(ValueError, "Invalid module inventory"):
                    check_imports(root, "SAAS_MODULES=" + json.dumps(modules))


@unittest.skipUnless(shutil.which("lake"), "Lean toolchain is required for compiler regression tests")
class LeanImportsRegressionTests(unittest.TestCase):
    def test_commented_import_cannot_hide_a_model_with_a_custom_axiom(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary) / "formal"
            shutil.copytree(FORMAL, root, ignore=shutil.ignore_patterns(".lake"))
            entrypoint = root / "Saas.lean"
            original = entrypoint.read_text(encoding="utf-8")
            (root / "Saas" / "NewModel.lean").write_text(
                "namespace HiddenModel\naxiom fake : False\nend HiddenModel\n", encoding="utf-8",
            )
            entrypoint.write_text(
                original + "\n/- outer comment\n/- nested comment -/\nimport Saas.NewModel\n-/\n",
                encoding="utf-8",
            )

            def lean(*arguments):
                return subprocess.run(
                    ["lake", *arguments], cwd=root, check=False,
                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, encoding="utf-8",
                )

            build = lean("build")
            self.assertEqual(build.returncode, 0, build.stdout)
            audit = lean("env", "lean", "-DwarningAsError=true", "Audit.lean")
            self.assertEqual(audit.returncode, 0, audit.stdout)
            with self.assertRaisesRegex(ValueError, "Saas.NewModel"):
                check_imports(root, audit.stdout)

            (root / "Saas" / "NewModel.lean").write_text(
                "def newModel : Nat := 1\n", encoding="utf-8",
            )
            rules = root / "Saas" / "Scenarios.lean"
            rules.write_text("import Saas.NewModel\n" + rules.read_text(encoding="utf-8"), encoding="utf-8")
            build = lean("build")
            self.assertEqual(build.returncode, 0, build.stdout)
            audit = lean("env", "lean", "-DwarningAsError=true", "Audit.lean")
            self.assertEqual(audit.returncode, 0, audit.stdout)
            check_imports(root, audit.stdout)

            (root / "Saas" / "NewModel.lean").write_text(
                "namespace HiddenModel\naxiom fake : False\nend HiddenModel\n", encoding="utf-8",
            )
            build = lean("build")
            self.assertEqual(build.returncode, 0, build.stdout)
            audit = lean("env", "lean", "-DwarningAsError=true", "Audit.lean")
            self.assertNotEqual(audit.returncode, 0, audit.stdout)
            self.assertIn("Unapproved axiom HiddenModel.fake", audit.stdout)


if __name__ == "__main__":
    unittest.main()
