import tempfile
from pathlib import Path
import unittest

from formal_check import check_imports


class FormalImportsTests(unittest.TestCase):
    def test_unimported_proof_cannot_be_silently_excluded(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Saas").mkdir()
            (root / "Saas" / "Rules.lean").write_text("", encoding="utf-8")
            (root / "Saas.lean").write_text("", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Saas.Rules"):
                check_imports(root)
            (root / "Saas.lean").write_text("import Saas.Rules\n", encoding="utf-8")
            check_imports(root)

    def test_deleted_module_is_not_accepted(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Saas.lean").write_text("import Saas.Missing\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Saas.Missing"):
                check_imports(root)

    def test_nested_entrypoint_names_are_still_model_modules(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "Saas").mkdir()
            (root / "Saas" / "Main.lean").write_text("", encoding="utf-8")
            (root / "Saas.lean").write_text("", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Saas.Main"):
                check_imports(root)

    def test_modules_cannot_escape_the_audited_module_tree(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "External.lean").write_text("", encoding="utf-8")
            (root / "Saas.lean").write_text("import External\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "formal/Saas"):
                check_imports(root)


if __name__ == "__main__":
    unittest.main()
