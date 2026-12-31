"""Regression cases for documentation and error-code resource validation."""

from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from check_error_catalog import validate_error_catalog


ANALYZER_MESSAGES = """<root>
  <data name="SPO0001_Title"><value>Missing partial declaration</value></data>
  <data name="SPO0001_Message"><value>Declare the entity partial</value></data>
</root>
"""
RUNTIME_MESSAGES = """<root>
  <data name="ModelFailure">
    <value>The model could not open</value>
    <comment>Error codes: SPO1001</comment>
  </data>
</root>
"""


class ErrorCatalogTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.write("src/Example.cs", 'const string Analyzer = "SPO0001", Runtime = "SPO1001";')
        self.write("docs/error-codes.md", """## Analyzer codes
| `SPO0001` | generator | Missing partial declaration | Declare the class partial |
## Runtime codes
| `SPO1001` | ModelException | public | Missing database capability | Use a compatible provider |
""")
        for suffix in ("", ".de", ".hr", ".es"):
            self.write(f"src/DiagnosticMessages{suffix}.resx", ANALYZER_MESSAGES)
            self.write(f"src/CoreMessages{suffix}.resx", RUNTIME_MESSAGES)

    def write(self, name, content):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")

    def test_catalog_accepts_all_four_complete_cultures(self):
        self.assertEqual(validate_error_catalog(self.root), [])

    def test_runtime_code_also_used_by_compiler_needs_both_resource_registrations(self):
        self.write("src/Compiler.cs", 'private static readonly DiagnosticDescriptor CrossLayer = Error("SPO1001");')
        problems = validate_error_catalog(self.root)
        self.assertIn("DiagnosticMessages.resx: missing SPO1001_Title", problems)
        self.assertIn("DiagnosticMessages.resx: missing SPO1001_Message", problems)

        messages = ANALYZER_MESSAGES.replace("</root>", """
  <data name="SPO1001_Title"><value>Missing database capability</value></data>
  <data name="SPO1001_Message"><value>Use a compatible provider</value></data>
</root>
""")
        for suffix in ("", ".de", ".hr", ".es"):
            self.write(f"src/DiagnosticMessages{suffix}.resx", messages)
        self.assertEqual(validate_error_catalog(self.root), [])

        for suffix in ("", ".de", ".hr", ".es"):
            self.write(f"src/CoreMessages{suffix}.resx", "<root />")
        self.assertIn("SPO1001: missing runtime error-code resource registration", validate_error_catalog(self.root))

    def test_missing_localized_analyzer_message_is_rejected(self):
        self.write("src/DiagnosticMessages.es.resx", ANALYZER_MESSAGES.replace(
            '<data name="SPO0001_Message"><value>Declare the entity partial</value></data>', "",
        ))
        self.assertIn(
            "DiagnosticMessages.es.resx:SPO0001_Message: missing localized error codes SPO0001",
            validate_error_catalog(self.root),
        )

    def test_missing_localized_runtime_registration_is_rejected(self):
        self.write("src/CoreMessages.hr.resx", RUNTIME_MESSAGES.replace(
            "<comment>Error codes: SPO1001</comment>", "",
        ))
        self.assertIn(
            "CoreMessages.hr.resx:ModelFailure: missing localized error codes SPO1001",
            validate_error_catalog(self.root),
        )

    def test_missing_resolution_is_rejected(self):
        catalog = self.root / "docs/error-codes.md"
        self.write("docs/error-codes.md", catalog.read_text(encoding="utf-8").replace(
            "Use a compatible provider", "",
        ))
        self.assertIn("error-codes.md:4: SPO1001 needs a cause and a resolution", validate_error_catalog(self.root))

    def test_new_code_requires_documentation_and_resources(self):
        self.write("src/Another.cs", 'const string Runtime = "SPO1999";')
        problems = validate_error_catalog(self.root)
        self.assertIn("SPO1999: missing active error catalog row", problems)
        self.assertIn("SPO1999: missing runtime error-code resource registration", problems)


if __name__ == "__main__":
    unittest.main()
