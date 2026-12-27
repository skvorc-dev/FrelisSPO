#!/usr/bin/env python3
"""Finalize the README and archive metadata of an unsigned NuGet pack output."""

import argparse
import hashlib
import os
from pathlib import Path
import tempfile
import xml.etree.ElementTree as ET
import zipfile


RELATIONSHIPS = "_rels/.rels"
RELATIONSHIP_NAMESPACE = "http://schemas.openxmlformats.org/package/2006/relationships"
CORE_PROPERTIES = "package/services/metadata/core-properties/coreProperties.psmdcp"
ZIP_EPOCH = (1980, 1, 1, 0, 0, 0)


def normalize_relationships(data, old_core):
    """Use a stable OPC part path and relationship IDs."""
    root = ET.fromstring(data)
    core_links = [entry for entry in root if entry.get("Target") == "/" + old_core]
    if len(core_links) != 1:
        raise ValueError("Expected one OPC relationship to the core-properties part")
    core_links[0].set("Target", "/" + CORE_PROPERTIES)

    for entry in root:
        identity = "\0".join(entry.get(key, "") for key in ("Type", "Target", "TargetMode"))
        entry.set("Id", "R" + hashlib.sha256(identity.encode("utf-8")).hexdigest()[:16])

    root[:] = sorted(root, key=lambda entry: (entry.get("Type", ""), entry.get("Target", "")))
    ET.register_namespace("", RELATIONSHIP_NAMESPACE)
    ET.indent(root, space="  ")
    return ET.tostring(root, encoding="utf-8", xml_declaration=True)


def normalize(package):
    """Stamp the README and normalize archive metadata before signing or publication."""
    package = Path(package)
    with tempfile.NamedTemporaryFile(dir=package.parent, prefix=package.name + ".", delete=False) as handle:
        temporary = Path(handle.name)
    try:
        with zipfile.ZipFile(package) as source, zipfile.ZipFile(temporary, "w") as target:
            names = source.namelist()
            if ".signature.p7s" in names:
                raise ValueError(f"{package.name} is already signed")
            if len(names) != len(set(names)):
                raise ValueError(f"{package.name} contains duplicate entry names")
            core_properties = [name for name in names if name.endswith(".psmdcp")]
            if len(core_properties) != 1 or RELATIONSHIPS not in names:
                raise ValueError(f"{package.name} must contain one OPC core-properties part and its relationships")
            old_core = core_properties[0]
            manifests = [name for name in names if "/" not in name and name.endswith(".nuspec")]
            readme = None
            version = None
            if len(manifests) == 1:
                metadata = ET.fromstring(source.read(manifests[0])).find("{*}metadata")
                readme = metadata.findtext("{*}readme")
                version = metadata.findtext("{*}version")
            paths = {CORE_PROPERTIES if name == old_core else name: name for name in names}
            for path, source_path in sorted(paths.items()):
                data = source.read(source_path)
                if path == readme and b"{version}" in data:
                    if not version:
                        raise ValueError(f"{package.name} is missing the README version")
                    data = data.replace(b"{version}", version.encode("utf-8"))
                if path == RELATIONSHIPS:
                    data = normalize_relationships(data, old_core)
                info = zipfile.ZipInfo(path, ZIP_EPOCH)
                info.create_system = 3
                info.external_attr = (0o40755 if info.is_dir() else 0o100644) << 16
                target.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)

        os.chmod(temporary, package.stat().st_mode & 0o777)
        os.replace(temporary, package)
    finally:
        temporary.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    arguments = parser.parse_args()
    normalize(arguments.archive)


if __name__ == "__main__":
    main()
