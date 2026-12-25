"""Regression cases for the software bill of materials written for released packages."""

import hashlib
import json
import zipfile
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from generate_sbom import MAX_NUSPEC_BYTES, SbomError, build_document, main

CREATED = "2000-01-01T00:00:00Z"


def nuspec(package_id, dependencies="", license_line='<license type="expression">MIT</license>', version="1.2.3-alpha.1"):
    return f"""<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>{package_id}</id>
    <version>{version}</version>
    {license_line}
    <dependencies>{dependencies}</dependencies>
  </metadata>
</package>
"""


class GenerateSbomTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def pack(self, file_name, content, entry="Example.nuspec", extra=()):
        path = self.root / file_name
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr(entry, content)
            for name, data in extra:
                archive.writestr(name, data)
        return path

    def relationships(self, document):
        names = {p["SPDXID"]: p["name"] for p in document["packages"]}
        names["SPDXRef-DOCUMENT"] = "document"
        return {
            (names[r["spdxElementId"]], r["relationshipType"], names[r["relatedSpdxElement"]])
            for r in document["relationships"]
        }

    def test_packages_carry_id_version_licence_and_file_digest(self):
        path = self.pack("Example.Core.nupkg", nuspec("Example.Core"))

        package = build_document(self.root, CREATED)["packages"][0]

        self.assertEqual("Example.Core", package["name"])
        self.assertEqual("1.2.3-alpha.1", package["versionInfo"])
        self.assertEqual("MIT", package["licenseDeclared"])
        self.assertEqual("Example.Core.nupkg", package["packageFileName"])
        self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), package["checksums"][0]["checksumValue"])
        self.assertEqual("pkg:nuget/Example.Core@1.2.3-alpha.1", package["externalRefs"][0]["referenceLocator"])

    def test_dependencies_link_packed_packages_and_list_external_ones_once(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core", '<dependency id="Other.Library" version="4.0.0" />'))
        self.pack("Example.Sqlite.nupkg", nuspec("Example.Sqlite", """
            <group targetFramework="net10.0">
              <dependency id="Example.Core" version="1.2.3-alpha.1" />
              <dependency id="Other.Library" version="4.0.0" />
            </group>
            <group targetFramework="net11.0">
              <dependency id="Example.Core" version="1.2.3-alpha.1" />
              <dependency id="Ranged.Library" version="[2.0.0, 3.0.0)" />
            </group>"""))

        document = build_document(self.root, CREATED)

        self.assertEqual(
            ["Example.Core", "Example.Sqlite", "Other.Library", "Ranged.Library"],
            [p["name"] for p in document["packages"]])
        self.assertEqual({
            ("document", "DESCRIBES", "Example.Core"),
            ("document", "DESCRIBES", "Example.Sqlite"),
            ("Example.Core", "DEPENDS_ON", "Other.Library"),
            ("Example.Sqlite", "DEPENDS_ON", "Example.Core"),
            ("Example.Sqlite", "DEPENDS_ON", "Other.Library"),
            ("Example.Sqlite", "DEPENDS_ON", "Ranged.Library"),
        }, self.relationships(document))
        self.assertEqual(len(document["relationships"]), 6)
        ranged = document["packages"][3]
        self.assertEqual("[2.0.0, 3.0.0)", ranged["versionInfo"])
        self.assertEqual("pkg:nuget/Ranged.Library", ranged["externalRefs"][0]["referenceLocator"])

    def test_libraries_bundled_in_a_tool_are_listed_as_contained(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core"))
        deps = {"libraries": {
            "Example.Tool/1.2.3-alpha.1": {"type": "project"},
            "Example.Core/1.2.3-alpha.1": {"type": "project"},
            "Native.Library/2.1.0": {"type": "package"},
            "Microsoft.NETCore.App/10.0.0": {"type": "reference"},
        }}
        self.pack("Example.Tool.nupkg", nuspec("Example.Tool"),
                  extra=[("tools/net10.0/any/Example.Tool.deps.json", "\ufeff" + json.dumps(deps))])

        document = build_document(self.root, CREATED)

        self.assertEqual({
            ("document", "DESCRIBES", "Example.Core"),
            ("document", "DESCRIBES", "Example.Tool"),
            ("Example.Tool", "CONTAINS", "Example.Core"),
            ("Example.Tool", "CONTAINS", "Native.Library"),
        }, self.relationships(document))
        self.assertEqual("2.1.0", document["packages"][2]["versionInfo"])

    def test_an_invalid_dependency_manifest_is_refused(self):
        for content in ("{", "{}", '{"libraries": []}', '{"libraries": {"A": {"type": "package"}}}'):
            with self.subTest(content):
                self.pack("Example.Tool.nupkg", nuspec("Example.Tool"), extra=[("tools/a.deps.json", content)])
                with self.assertRaises(SbomError):
                    build_document(self.root, CREATED)

    def test_only_the_timestamp_changes_between_runs(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core"))

        first = build_document(self.root, CREATED)
        second = build_document(self.root, "2001-01-01T00:00:00Z")

        second["creationInfo"]["created"] = CREATED
        self.assertEqual(json.dumps(first), json.dumps(second))

    def test_the_namespace_follows_the_package_content(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core"))
        first = build_document(self.root, CREATED)["documentNamespace"]
        self.pack("Example.Core.nupkg", nuspec("Example.Core", version="1.2.4"))

        self.assertNotEqual(first, build_document(self.root, CREATED)["documentNamespace"])

    def test_a_licence_file_is_not_reported_as_an_expression(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core", license_line='<license type="file">LICENSE</license>'))

        self.assertEqual("NOASSERTION", build_document(self.root, CREATED)["packages"][0]["licenseDeclared"])

    def test_nothing_is_extracted(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core"), extra=[("../escape.txt", "x"), ("lib/a.dll", "x")])

        build_document(self.root, CREATED)

        self.assertEqual(["Example.Core.nupkg"], sorted(p.name for p in self.root.iterdir()))
        self.assertFalse((self.root.parent / "escape.txt").exists())

    def test_unsafe_or_incomplete_packages_are_refused(self):
        entities = '<?xml version="1.0"?><!DOCTYPE package [<!ENTITY a "aaaa">]><package>&a;</package>'
        cases = {
            "document type": entities,
            "document type in UTF-16": entities.replace("1.0", '1.0" encoding="utf-16', 1).encode("utf-16"),
            "not XML": "<package>",
            "no metadata": "<package />",
            "no id": nuspec(""),
            "too large": nuspec("Example.Core") + " " * MAX_NUSPEC_BYTES,
        }
        for name, content in cases.items():
            with self.subTest(name):
                self.pack("Example.Core.nupkg", content)
                with self.assertRaises(SbomError):
                    build_document(self.root, CREATED)

    def test_the_nuspec_must_be_at_the_package_root(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core"), entry="nested/Example.nuspec")

        with self.assertRaises(SbomError):
            build_document(self.root, CREATED)

    def test_one_package_id_cannot_be_packed_twice(self):
        self.pack("Example.Core.1.nupkg", nuspec("Example.Core"))
        self.pack("Example.Core.2.nupkg", nuspec("example.core", version="2.0.0"))

        with self.assertRaises(SbomError):
            build_document(self.root, CREATED)

    def test_the_command_fails_without_packages_and_writes_nothing(self):
        output = self.root / "bom.spdx.json"

        self.assertEqual(1, main([str(self.root), "--output", str(output)]))
        self.assertFalse(output.exists())

    def test_the_command_writes_an_spdx_document(self):
        self.pack("Example.Core.nupkg", nuspec("Example.Core"))
        output = self.root / "bom.spdx.json"

        self.assertEqual(0, main([str(self.root), "--output", str(output)]))
        self.assertEqual("SPDX-2.3", json.loads(output.read_text(encoding="utf-8"))["spdxVersion"])


if __name__ == "__main__":
    unittest.main()
