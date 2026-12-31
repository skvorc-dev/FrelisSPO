#!/usr/bin/env python3
"""Verify the preview package inventory, dependency groups, and repeatability."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET
import zipfile


HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
PACKAGE_METADATA = "{*}metadata"
PACKAGE_ID = "{*}id"
PREVIEW_FRAMEWORK = "net10.0"
CULTURES = ("de", "hr", "es")
REPOSITORY = "https://github.com/skvorc-dev/FrelisSPO"
GIT_COMMIT = re.compile(r"[0-9a-f]{40}")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read_metadata(archive):
    manifests = [name for name in archive.namelist() if name.endswith(".nuspec") and "/" not in name]
    require(len(manifests) == 1, f"{archive.filename}: expected one nuspec")
    return ET.fromstring(archive.read(manifests[0])).find(PACKAGE_METADATA)


def inventory(directory):
    packages = {}
    for path in sorted(directory.glob("*.nupkg")):
        with zipfile.ZipFile(path) as archive:
            metadata = read_metadata(archive)
            identifier = metadata.findtext(PACKAGE_ID)
        require(identifier and identifier not in packages, f"{path.name}: duplicate or missing package ID")
        packages[identifier] = path
    return packages


def verify_identity(archive, metadata, identifier, rule, expected_commit=None):
    for key in ("description", "tags", "readme", "icon"):
        require(metadata.findtext(f"{{*}}{key}"), f"{identifier}: missing {key}")
    require(metadata.findtext("{*}license") == "MIT", f"{identifier}: expected the MIT license")
    readme = metadata.findtext("{*}readme")
    require(readme in archive.namelist(), f"{identifier}: readme is missing from the archive")
    page = REPO / "docs" / "package-pages" / f"{identifier}.md"
    if not page.is_file():
        page = (REPO / rule["project"]).with_name("README.md")
    packed_readme = archive.read(readme).decode("utf-8")
    version = metadata.findtext("{*}version")
    template = page.read_text(encoding="utf-8")
    require("{version}" in template, f"{identifier}: readme template has no version token")
    require("{version}" not in packed_readme and version in packed_readme,
            f"{identifier}: packed readme does not name package version {version}")
    require(packed_readme.splitlines() == template.replace("{version}", version).splitlines(),
            f"{identifier}: packed readme differs from its source template")
    announces_preview = any("Development pre-release" in line for line in packed_readme.splitlines()[:10])
    is_preview = "-" in version.split("+", 1)[0]
    require(announces_preview == is_preview, f"{identifier}: the readme's pre-release notice does not match {version}")
    require(metadata.findtext("{*}icon") in archive.namelist(), f"{identifier}: icon is missing from the archive")

    repository = metadata.find("{*}repository")
    require(repository is not None and repository.get("type") == "git" and repository.get("url") == REPOSITORY,
            f"{identifier}: package repository metadata does not name the public Git repository")
    require(GIT_COMMIT.fullmatch(repository.get("commit", "")), f"{identifier}: missing source commit")
    if expected_commit is not None:
        require(repository.get("commit") == expected_commit,
                f"{identifier}: source commit {repository.get('commit')} does not match {expected_commit}")
    require(not repository.get("branch"), f"{identifier}: the pack must be independent of the checkout branch")

    actual_types = [node.get("name") for node in metadata.findall("{*}packageTypes/{*}packageType")]
    expected_types = [rule["package_type"]] if "package_type" in rule else []
    require(actual_types == expected_types, f"{identifier}: package types {actual_types}, expected {expected_types}")


def verify_dependencies(metadata, identifier, rule, version, centrally_pinned):
    groups = metadata.findall("{*}dependencies/{*}group")
    frameworks = [group.get("targetFramework") for group in groups]
    expected_frameworks = [PREVIEW_FRAMEWORK] if "package_type" not in rule else []
    require(frameworks == expected_frameworks, f"{identifier}: dependency frameworks {frameworks}, expected {expected_frameworks}")

    dependencies = [child for group in groups for child in group.findall("{*}dependency")]
    dependencies += metadata.findall("{*}dependencies/{*}dependency")
    actual_names = sorted(dependency.get("id") for dependency in dependencies)
    require(actual_names == sorted(rule["dependencies"]),
            f"{identifier}: dependencies {actual_names}, expected {sorted(rule['dependencies'])}")
    for dependency in dependencies:
        name = dependency.get("id")
        expected_version = version if name.startswith("Frelis.SPO") else centrally_pinned.get(name)
        actual_version = dependency.get("version")
        require(expected_version and actual_version in (expected_version, f"[{expected_version}, )"),
                f"{identifier}: {name} has version {actual_version}, expected {expected_version}")
        if identifier == "Frelis.SPO" and name == "Frelis.SPO.Core":
            require(dependency.get("include") == "All",
                    f"{identifier}: the Core dependency must carry the generator and build assets")

    frameworks = {
        group.get("targetFramework") for group in metadata.findall("{*}frameworkReferences/{*}group")
    }
    framework_references = sorted(node.get("name") for node in metadata.findall("{*}frameworkReferences/{*}group/{*}frameworkReference"))
    require(framework_references == sorted(rule["framework_references"]),
            f"{identifier}: framework references {framework_references}, expected {sorted(rule['framework_references'])}")
    require(frameworks == ({PREVIEW_FRAMEWORK} if framework_references else set()),
            f"{identifier}: unexpected framework-reference groups {frameworks}")


def verify_content(archive, identifier, rule):
    names = set(archive.namelist())
    expected_resources = {path.format(culture=culture) for path in rule.get("resources", ()) for culture in CULTURES}
    actual_resources = {name for name in names if name.endswith(".resources.dll")}
    require(actual_resources == expected_resources,
            f"{identifier}: missing resources {sorted(expected_resources - actual_resources)}. "
            f"Unexpected resources {sorted(actual_resources - expected_resources)}.")
    missing_analyzers = set(rule.get("analyzers", ())) - names
    require(not missing_analyzers, f"{identifier}: missing analyzer files {sorted(missing_analyzers)}")


def verify_pdb(pdb, identifier):
    require(pdb.startswith(b"BSJB") and b"https://raw.githubusercontent.com/skvorc-dev/FrelisSPO/" in pdb,
            f"{identifier}: the portable PDB is missing public Source Link records")
    require(b'"/_/*"' in pdb, f"{identifier}: Source Link paths must be relative to the mapped repository root")


def verify_tool(archive, identifier, rule, version, centrally_pinned):
    """A tool has no nuspec dependencies: what it needs travels in the package, with its own PDBs."""
    tool = rule["tool"]
    folder = f"tools/{PREVIEW_FRAMEWORK}/any/"
    names = set(archive.namelist())
    stem = tool["entry_point"].removesuffix(".dll")
    for name in ("DotnetToolSettings.xml", tool["entry_point"], f"{stem}.runtimeconfig.json", f"{stem}.deps.json"):
        require(folder + name in names, f"{identifier}: missing {folder + name}")

    commands = ET.fromstring(archive.read(folder + "DotnetToolSettings.xml")).findall(".//Command")
    require([(node.get("Name"), node.get("EntryPoint"), node.get("Runner")) for node in commands]
            == [(tool["command"], tool["entry_point"], "dotnet")], f"{identifier}: unexpected tool commands")

    libraries = dict(key.split("/", 1) for key in json.loads(archive.read(folder + f"{stem}.deps.json"))["libraries"])
    libraries.pop(identifier, None)
    require(sorted(libraries) == sorted(tool["libraries"]),
            f"{identifier}: bundled libraries {sorted(libraries)}, expected {sorted(tool['libraries'])}")
    for name, actual_version in libraries.items():
        ours = name.startswith("Frelis.SPO")
        expected_version = version if ours else centrally_pinned.get(name)
        # A transitive package has no central pin: its version follows the pinned package that brings it.
        require(actual_version == expected_version or (not ours and expected_version is None),
                f"{identifier}: {name} has version {actual_version}, expected {expected_version}")
        if ours:
            require(f"{folder}{name}.dll" in names, f"{identifier}: missing the bundled {name}.dll")
    for name in [identifier, *(name for name in libraries if name.startswith("Frelis.SPO"))]:
        require(f"{folder}{name}.pdb" in names, f"{identifier}: missing {name}.pdb")
        verify_pdb(archive.read(f"{folder}{name}.pdb"), identifier)


def verify_symbols(directory, identifier, version, rule):
    path = directory / f"{identifier}.{version}.snupkg"
    require(path.is_file() == rule["symbols"], f"{identifier}: unexpected symbol archive state")
    if not rule["symbols"]:
        return
    with zipfile.ZipFile(path) as symbols:
        metadata = read_metadata(symbols)
        require(metadata.findtext(PACKAGE_ID) == identifier and metadata.findtext("{*}version") == version,
                f"{path.name}: symbol identity does not match the package")
        binary_pdb = f"lib/{PREVIEW_FRAMEWORK}/{rule.get('assembly', identifier)}.pdb"
        require(binary_pdb in symbols.namelist(), f"{identifier}: missing {binary_pdb}")
        verify_pdb(symbols.read(binary_pdb), identifier)


def compare(first, second):
    digests = []
    for directory in (first, second):
        files = [*directory.glob("*.nupkg"), *directory.glob("*.snupkg")]
        digests.append({path.name: hashlib.sha256(path.read_bytes()).hexdigest() for path in files})
    changed = sorted(name for name in digests[0].keys() | digests[1].keys() if digests[0].get(name) != digests[1].get(name))
    require(not changed, f"Packages differ between independent packs: {', '.join(changed)}")
    print(f"{len(digests[0])} package and symbol archives are byte-identical across both packs.")


def project_is_packable(relative_path):
    project = REPO / relative_path
    return project.is_file() and ET.parse(project).findtext(".//IsPackable", "").lower() == "true"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--compare", type=Path, help="an independent pack output to compare by SHA-256")
    parser.add_argument("--expect-version", help="require the selected release version in every package")
    parser.add_argument("--expect-commit", help="require the selected source commit in every package")
    parser.add_argument("--available-projects", action="store_true", help="permit an unmerged follow-up project to be absent in a draft checkout")
    arguments = parser.parse_args()
    expected = json.loads((HERE / "package-inventory.json").read_text(encoding="utf-8"))
    if arguments.available_projects:
        expected = {
            identifier: rule for identifier, rule in expected.items()
            if not rule.get("pending_integration") or project_is_packable(rule["project"])
        }

    centrally_pinned = {
        node.get("Include"): node.get("Version") for node in ET.parse(REPO / "Directory.Packages.props").findall(".//PackageVersion")
    }
    actual = inventory(arguments.directory)
    require(actual.keys() == expected.keys(),
            f"Missing packages {sorted(expected.keys() - actual.keys())}. Unexpected packages {sorted(actual.keys() - expected.keys())}.")
    versions = set()
    for identifier, path in actual.items():
        with zipfile.ZipFile(path) as archive:
            metadata = read_metadata(archive)
            version = metadata.findtext("{*}version")
            versions.add(version)
            if arguments.expect_version is not None:
                require(version == arguments.expect_version,
                        f"{identifier}: version {version} does not match {arguments.expect_version}")
            verify_identity(archive, metadata, identifier, expected[identifier], arguments.expect_commit)
            verify_dependencies(metadata, identifier, expected[identifier], version, centrally_pinned)
            verify_content(archive, identifier, expected[identifier])
            if "tool" in expected[identifier]:
                verify_tool(archive, identifier, expected[identifier], version, centrally_pinned)
            verify_symbols(arguments.directory, identifier, version, expected[identifier])

    require(len(versions) == 1, f"Packages do not share one version: {versions}")
    version = next(iter(versions))
    symbol_names = {path.name for path in arguments.directory.glob("*.snupkg")}
    expected_symbols = {f"{name}.{version}.snupkg" for name, rule in expected.items() if rule["symbols"]}
    require(symbol_names == expected_symbols, f"Unexpected symbol archives {sorted(symbol_names - expected_symbols)}.")
    print(f"Verified the metadata, dependencies, and symbols for {len(actual)} packages.")
    if arguments.compare:
        compare(arguments.directory, arguments.compare)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError) as error:
        raise SystemExit(error) from error
