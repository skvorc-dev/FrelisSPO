"""Validate the public error catalog against source codes and localized resources."""

from pathlib import Path
import re
import xml.etree.ElementTree as ET


CODE = re.compile(r"SPO[0-9]{4}(?![0-9])")
SOURCE_CODE = re.compile(r'"(SPO[0-9]{4})"')
COMPILER_DESCRIPTOR = re.compile(r'\bDiagnosticDescriptor\s+\w+\s*=\s*(?:Error|Warning)\(\s*"(SPO[0-9]{4})"')
CATALOG_ROW = re.compile(r"^\|\s*`(SPO[0-9]{4})`\s*\|")
CELL_SEPARATOR = re.compile(r"(?<!\\)\|")
REGISTRATION = re.compile(r"^\s*Error codes:\s*(SPO[0-9]{4}(?:\s*,\s*SPO[0-9]{4})*)\s*$", re.MULTILINE)
CULTURES = ("", ".de", ".hr", ".es")
ACTIVE_SECTIONS = {"## Analyzer codes": 4, "## Runtime codes": 5}
CATALOG_SECTIONS = {*ACTIVE_SECTIONS, "## Retired generator codes"}


def source_codes(source):
    declarations = set()
    compiler_descriptors = set()
    for file in source.rglob("*.cs"):
        if {"obj", "bin"}.intersection(file.relative_to(source).parts):
            continue
        text = file.read_text(encoding="utf-8-sig")
        declarations.update(SOURCE_CODE.findall(text))
        compiler_descriptors.update(COMPILER_DESCRIPTOR.findall(text))
    return declarations, compiler_descriptors


def catalog_rows(catalog):
    active = set()
    retired = set()
    problems = []
    section = None
    for number, line in enumerate(catalog.read_text(encoding="utf-8").splitlines(), 1):
        if line.startswith("## "):
            section = line
        if section not in CATALOG_SECTIONS or not (row := CATALOG_ROW.match(line)):
            continue
        code = row[1]
        if code in active or code in retired:
            problems.append(f"{catalog.name}:{number}: duplicated catalog row for {code}")
            continue
        cells = [cell.strip() for cell in CELL_SEPARATOR.split(line)[1:-1]]
        if section == "## Retired generator codes" or "retired" in cells[1:3]:
            retired.add(code)
            continue
        active.add(code)
        if len(cells) != ACTIVE_SECTIONS[section] or any(value in ("", "—") for value in cells[-2:]):
            problems.append(f"{catalog.name}:{number}: {code} needs a cause and a resolution")
    return active, retired, problems


def resource_registrations(file):
    registered = {}
    for element in ET.parse(file).getroot().findall("data"):
        key = element.attrib["name"]
        codes = set(CODE.findall(key))
        codes.update(code for label in REGISTRATION.findall(element.findtext("comment", ""))
                     for code in CODE.findall(label))
        if codes:
            registered[key] = (codes, bool(element.findtext("value", "").strip()))
    return registered


def validate_localizations(source, declarations, compiler_descriptors):
    problems = []
    runtime = set()
    analyzer = set()
    for base in sorted(source.rglob("*.resx")):
        if base.name.count(".") != 1 or {"obj", "bin"}.intersection(base.relative_to(source).parts):
            continue
        neutral = resource_registrations(base)
        if not neutral:
            continue
        if base.name == "DiagnosticMessages.resx":
            for key, (codes, _) in neutral.items():
                analyzer.update((code, key) for code in codes)
        else:
            for codes, _ in neutral.values():
                runtime.update(codes)
        for suffix in CULTURES:
            localized = base.with_name(f"{base.stem}{suffix}.resx")
            if not localized.is_file():
                problems.append(f"{localized.name}: missing error-code resource file")
                continue
            registrations = neutral if not suffix else resource_registrations(localized)
            for key, (codes, _) in neutral.items():
                if registrations.get(key) != (codes, True):
                    problems.append(f"{localized.name}:{key}: missing localized error codes {', '.join(sorted(codes))}")
            for key in sorted(registrations.keys() - neutral.keys()):
                problems.append(f"{localized.name}:{key}: error-code registration is absent from {base.name}")
    for code in sorted(declarations):
        if code < "SPO1000" or code in compiler_descriptors:
            for suffix in ("Title", "Message"):
                if (code, f"{code}_{suffix}") not in analyzer:
                    problems.append(f"DiagnosticMessages.resx: missing {code}_{suffix}")
        if code >= "SPO1000" and code not in runtime:
            problems.append(f"{code}: missing runtime error-code resource registration")
    return problems


def validate_error_catalog(root: Path):
    source = root / "src"
    declarations, compiler_descriptors = source_codes(source)
    active, retired, problems = catalog_rows(root / "docs/error-codes.md")
    problems.extend(f"{code}: missing active error catalog row" for code in sorted(declarations - active))
    problems.extend(f"{code}: active catalog row has no source code" for code in sorted(active - declarations))
    problems.extend(f"{code}: retired code is still declared in source" for code in sorted(declarations & retired))
    problems.extend(validate_localizations(source, declarations, compiler_descriptors))
    return problems
