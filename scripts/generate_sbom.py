#!/usr/bin/env python3
"""Write an SPDX 2.3 JSON software bill of materials for a folder of packed .nupkg files.

Only the root .nuspec of each package and the .deps.json of a bundled tool are read, in memory; nothing is extracted
to disk. The document lists the packed packages with their SHA-256, the direct dependencies their nuspec files declare
and the NuGet packages a tool carries inside. Apart from creationInfo.created, the same packages always give the same
document.
"""

import argparse
import hashlib
import json
import re
import sys
import xml.etree.ElementTree as ElementTree
import zipfile
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import quote
from xml.parsers import expat

MAX_NUSPEC_BYTES = 1024 * 1024
MAX_DEPS_BYTES = 4 * 1024 * 1024
NAMESPACE_BASE = "https://github.com/skvorc-dev/FrelisSPO/sbom/"
PACKAGE_ID = re.compile(r"[A-Za-z0-9_]+(?:[.-][A-Za-z0-9_]+)*")
PACKAGE_VERSION = re.compile(r"[0-9A-Za-z.+-]+")
LICENSE_EXPRESSION = re.compile(r"[A-Za-z0-9.+()-]+(?: [A-Za-z0-9.+()-]+)*")


class SbomError(Exception):
    """A package cannot be described truthfully."""


def _reject_doctype(*_):
    raise SbomError("a nuspec must not declare a document type")


def parse_xml(data):
    """Parse XML from a package, refusing document type declarations and therefore entity definitions."""
    checker = expat.ParserCreate()
    checker.StartDoctypeDeclHandler = _reject_doctype
    try:
        checker.Parse(data, True)
        return ElementTree.fromstring(data)
    except (expat.ExpatError, ElementTree.ParseError) as error:
        raise SbomError(f"invalid nuspec XML: {error}") from error


def local_name(element):
    return element.tag.rsplit("}", 1)[-1]


def child(element, name):
    return next((item for item in element if local_name(item) == name), None)


def checked(value, pattern, what):
    value = (value or "").strip()
    if not pattern.fullmatch(value):
        raise SbomError(f"missing or invalid {what}: {value!r}")
    return value


def read_entry(archive, name, limit):
    with archive.open(name) as stream:
        data = stream.read(limit + 1)
    if len(data) > limit:
        raise SbomError(f"{name} is too large")
    return data


def bundled_libraries(data):
    """Return the (id, version) of every library a .deps.json lists, the tool's own assembly included."""
    try:
        libraries = json.loads(data.decode("utf-8-sig"))["libraries"]
        entries = [(key, value["type"]) for key, value in libraries.items()]
    except (ValueError, KeyError, TypeError, AttributeError, RecursionError) as error:
        raise SbomError(f"invalid dependency manifest: {error!r}") from error
    result = set()
    for key, kind in entries:
        if kind in ("package", "project"):
            name, _, version = key.partition("/")
            result.add((checked(name, PACKAGE_ID, "bundled id"), checked(version, PACKAGE_VERSION, "bundled version")))
    return result


def read_archive(path):
    """Return the parsed nuspec and the libraries bundled under tools/."""
    try:
        with zipfile.ZipFile(path) as archive:
            names = archive.namelist()
            nuspecs = [n for n in names if "/" not in n and n.lower().endswith(".nuspec")]
            if len(nuspecs) != 1:
                raise SbomError("expected exactly one nuspec at the package root")
            nuspec = parse_xml(read_entry(archive, nuspecs[0], MAX_NUSPEC_BYTES))
            bundled = set()
            for name in names:
                if name.startswith("tools/") and name.endswith(".deps.json"):
                    bundled |= bundled_libraries(read_entry(archive, name, MAX_DEPS_BYTES))
    except zipfile.BadZipFile as error:
        raise SbomError(f"not a valid package: {error}") from error
    return nuspec, bundled


def read_package(path):
    """Return id, version, licence, dependencies, bundled libraries and digest of one .nupkg."""
    nuspec, bundled = read_archive(path)
    metadata = child(nuspec, "metadata")
    if metadata is None:
        raise SbomError("the nuspec has no metadata")

    def text(name):
        element = child(metadata, name)
        return None if element is None else element.text

    license_element = child(metadata, "license")
    license_id = "NOASSERTION"
    if license_element is not None and license_element.get("type") == "expression":
        license_id = checked(license_element.text, LICENSE_EXPRESSION, "licence expression")

    dependencies = set()
    container = child(metadata, "dependencies")
    if container is not None:
        # Dependencies are either direct children or grouped by target framework.
        for item in container.iter():
            if local_name(item) == "dependency":
                dependencies.add((
                    checked(item.get("id"), PACKAGE_ID, "dependency id"),
                    (item.get("version") or "").strip(),
                ))

    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()

    return {
        "id": checked(text("id"), PACKAGE_ID, "package id"),
        "version": checked(text("version"), PACKAGE_VERSION, "package version"),
        "license": license_id,
        "dependencies": sorted(dependencies, key=lambda d: (d[0].lower(), d[1])),
        "bundled": sorted(bundled, key=lambda d: (d[0].lower(), d[1])),
        "file": path.name,
        "sha256": digest,
    }


def purl(package_id, version):
    result = f"pkg:nuget/{quote(package_id)}"
    return f"{result}@{quote(version)}" if version else result


def spdx_package(spdx_id, name, version, license_id, locator):
    result = {
        "SPDXID": spdx_id,
        "name": name,
        "downloadLocation": "NOASSERTION",
        "filesAnalyzed": False,
        "licenseConcluded": "NOASSERTION",
        "licenseDeclared": license_id,
        "copyrightText": "NOASSERTION",
        "externalRefs": [{
            "referenceCategory": "PACKAGE-MANAGER",
            "referenceType": "purl",
            "referenceLocator": locator,
        }],
    }
    if version:
        result["versionInfo"] = version
    return result


def build_document(directory, created):
    paths = sorted(Path(directory).glob("*.nupkg"), key=lambda p: p.name)
    if not paths:
        raise SbomError(f"no .nupkg files in {directory}")

    released = []
    for path in paths:
        try:
            released.append(read_package(path))
        except SbomError as error:
            raise SbomError(f"{path.name}: {error}") from error
    released.sort(key=lambda p: p["id"].lower())

    ids = {}
    packages = []
    for number, package in enumerate(released, 1):
        key = package["id"].lower()
        if key in ids:
            raise SbomError(f"package {package['id']} is packed more than once")
        ids[key] = f"SPDXRef-Package-{number}"
        entry = spdx_package(ids[key], package["id"], package["version"], package["license"],
                             purl(package["id"], package["version"]))
        entry["packageFileName"] = package["file"]
        entry["checksums"] = [{"algorithm": "SHA256", "checksumValue": package["sha256"]}]
        packages.append(entry)

    # A dependency on another packed package points to it; every other one is listed as declared.
    versions = {p["id"].lower(): p["version"] for p in released}
    external = sorted(
        {d for p in released for d in p["dependencies"] + p["bundled"] if d[0].lower() not in versions},
        key=lambda d: (d[0].lower(), d[1]))
    external_ids = {}
    for number, (name, version_range) in enumerate(external, 1):
        external_ids[(name, version_range)] = f"SPDXRef-Dependency-{number}"
        # A bare version is NuGet's minimum (and default resolved) version; an interval names no single version.
        exact = version_range if PACKAGE_VERSION.fullmatch(version_range) else ""
        entry = spdx_package(external_ids[(name, version_range)], name, version_range, "NOASSERTION",
                             purl(name, exact))
        packages.append(entry)

    relationships = []
    for package in released:
        source = ids[package["id"].lower()]
        relationships.append(("SPDXRef-DOCUMENT", "DESCRIBES", source))
        for name, version_range in package["dependencies"]:
            target = ids.get(name.lower()) or external_ids[(name, version_range)]
            relationships.append((source, "DEPENDS_ON", target))
        for name, version in package["bundled"]:
            target = ids.get(name.lower()) or external_ids[(name, version)]
            if target != source:
                relationships.append((source, "CONTAINS", target))

    fingerprint = hashlib.sha256(
        "".join(f"{p['file']}:{p['sha256']}\n" for p in released).encode("utf-8")).hexdigest()
    return {
        "spdxVersion": "SPDX-2.3",
        "dataLicense": "CC0-1.0",
        "SPDXID": "SPDXRef-DOCUMENT",
        "name": "Frelis SPO packages",
        "documentNamespace": NAMESPACE_BASE + fingerprint,
        "creationInfo": {
            "created": created,
            "creators": ["Organization: Skvorc Dev", "Tool: generate_sbom.py"],
        },
        "comment": "DEPENDS_ON is a direct dependency as a nuspec declares it: the consumer's restore chooses the "
                   "resolved version, and transitive dependencies are not listed. CONTAINS is a NuGet package "
                   "bundled inside a tool, as its .deps.json names it.",
        "packages": packages,
        "relationships": [
            {"spdxElementId": source, "relationshipType": kind, "relatedSpdxElement": target}
            for source, kind, target in dict.fromkeys(relationships)
        ],
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("packages", type=Path, help="folder with the packed .nupkg files")
    parser.add_argument("--output", type=Path, required=True, help="SPDX JSON file to write")
    arguments = parser.parse_args(argv)
    created = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    try:
        document = build_document(arguments.packages, created)
    except (SbomError, OSError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    arguments.output.write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8", newline="\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
