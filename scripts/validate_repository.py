from pathlib import Path
import json
import sys

from smoke_samples import main as run_sample_smoke, validate_inventory

from provider_contract_reference import check_reference

root = Path(__file__).resolve().parents[1]
validate_inventory(root)
required = ["README.md", "LICENSE", "SECURITY.md", "CONTRIBUTING.md", "docs/ROADMAP.md", "docs/compatibility/features.json"]
missing = [p for p in required if not (root / p).is_file()]
if missing:
    raise SystemExit("Missing files: " + ", ".join(missing))
capabilities = json.loads((root / "docs/compatibility/features.json").read_text(encoding="utf-8"))
assert capabilities["schema_version"] == 1
allowed = {"planned", "specified", "implemented", "tested", "provider-verified", "release-ready", "external-planned", "unsupported", "experimental"}
for field in ("providers", "features"):
    for name, status in capabilities[field].items():
        assert status in allowed, f"Unknown feature status: {field}.{name}={status}"
import re

# Implemented capabilities name the tests that exercise them, including experimental ones (S-09).
evidence = capabilities.get("evidence", {})
evidence_statuses = {"implemented", "experimental", "tested", "provider-verified", "release-ready"}
claims = capabilities["providers"] | capabilities["features"]
test_sources = "\n".join(f.read_text(encoding="utf-8") for f in (root / "tests").rglob("*.cs") if "/obj/" not in f.as_posix() and "/bin/" not in f.as_posix())
for name, status in claims.items():
    if status in evidence_statuses:
        assert evidence.get(name), f"{name} is {status} but has no evidence"
for name, entries in evidence.items():
    assert claims.get(name) in evidence_statuses, f"evidence.{name} does not refer to an implemented capability"
    description = "\n".join(entries)
    test_classes = re.findall(r"\b([A-Z][A-Za-z0-9]+Tests)\b", description)
    test_scripts = re.findall(r"\b((?:scripts|tests)/[\w/.-]+\.(?:py|sh))\b", description)
    assert test_classes or test_scripts, f"evidence.{name} does not name a test class or script"
    for test_class in test_classes:
        assert re.search(rf"class {test_class}\b", test_sources), f"evidence.{name}: test class {test_class} not found"
    for script in test_scripts:
        assert (root / script).is_file(), f"evidence.{name}: test script {script} not found"

architecture = root / "docs/architecture"
overview = (architecture / "OVERVIEW.md").read_text(encoding="utf-8")
status_line = re.compile(r"^\*\*Status: (specified|implemented|tested|provider-verified|release-ready)\b")
for doc in sorted(architecture.glob("*.md")):
    if doc.name == "OVERVIEW.md":
        continue
    head = doc.read_text(encoding="utf-8").splitlines()[:5]
    if not any(status_line.match(line) for line in head):
        raise SystemExit(f"{doc.relative_to(root)}: missing '**Status: specified, not implemented.**' in its first 5 lines")
    if f"]({doc.name})" not in overview and f"](./{doc.name})" not in overview:
        raise SystemExit(f"{doc.relative_to(root)}: not linked from docs/architecture/OVERVIEW.md")
import re
import xml.etree.ElementTree as ET

# Every neutral .resx needs the same keys, with a non-empty value, in de, hr and es (D-41).
translations = ("de", "hr", "es")
placeholder = re.compile(r"\{\d+(?::[^}]*)?\}")
runtime_format_item = re.compile(r"\{\{|\{[0-9]+(?: *, *-?[0-9]+)? *(?::[^{}]*)?\}")
runtime_error_code = re.compile(r"\bSPO[0-9]{4}\b")
compiler_resource_groups = {"DiagnosticMessages", "CodeFixMessages"}
# These descriptions register code-only errors in the error catalog; no runtime accessor requests them.
catalog_only_runtime_keys = {"CoreMessages.SPO1226_Description", "CoreMessages.SPO1350_Description"}


def resource_keys(path):
    values = {}
    for data in ET.parse(path).getroot().iter("data"):
        values[data.get("name")] = (data.findtext("value") or "").strip()
    return values


runtime_message_keys = {}
for neutral in sorted((root / "src").rglob("*.resx")):
    if neutral.name.count(".") != 1:
        continue
    expected = resource_keys(neutral)
    for key, value in expected.items():
        if not value:
            raise SystemExit(f"{neutral.relative_to(root)}: neutral value for '{key}' is empty")
        if neutral.stem not in compiler_resource_groups:
            qualified = f"{neutral.stem}.{key}"
            if qualified in catalog_only_runtime_keys:
                continue
            if qualified in runtime_message_keys:
                raise SystemExit(f"{neutral.relative_to(root)}: duplicate runtime message key '{qualified}'")
            items = (item for item in runtime_format_item.findall(value) if item != "{{")
            codes = runtime_error_code.findall(value)
            runtime_message_keys[qualified] = ("".join(sorted(items)), "".join(sorted(codes)))
    for language in translations:
        culture = neutral.with_name(neutral.name.replace(".resx", f".{language}.resx"))
        if not culture.is_file():
            raise SystemExit(f"{neutral.relative_to(root)}: missing {culture.name}")
        actual = resource_keys(culture)
        for key in expected:
            if key not in actual:
                raise SystemExit(f"{culture.relative_to(root)}: missing key '{key}'")
            if not actual[key]:
                raise SystemExit(f"{culture.relative_to(root)}: empty value for key '{key}'")
            if sorted(placeholder.findall(actual[key])) != sorted(placeholder.findall(expected[key])):
                raise SystemExit(f"{culture.relative_to(root)}: placeholders of key '{key}' differ from {neutral.name}")
        for key in actual:
            if key not in expected:
                raise SystemExit(f"{culture.relative_to(root)}: key '{key}' is not in {neutral.name}")

# Runtime keys, composite format items, and literal error codes are part of the application catalog contract.
runtime_contract_path = root / "src/Frelis.SPO.Abstractions/Resources/RuntimeMessageKeys.txt"
runtime_contract = runtime_contract_path.read_text(encoding="utf-8").splitlines()
expected_contract = [f"{key}|{items}|{codes}" for key, (items, codes) in sorted(runtime_message_keys.items())]
if runtime_contract != expected_contract:
    differing = set(runtime_contract) ^ set(expected_contract)
    changed = sorted({line.split("|", 1)[0] for line in differing})
    detail = ", ".join(changed) if changed else "duplicate or out-of-order entries"
    raise SystemExit(f"{runtime_contract_path.relative_to(root)}: runtime resource contract differs: {detail}")

from check_error_catalog import validate_error_catalog

catalog_problems = validate_error_catalog(root)
if catalog_problems:
    raise SystemExit("\n".join(catalog_problems))

# Markdown tables: every row directly follows the header row (a comment in between ends the table) and has as many cells as the header.
table_delimiter = re.compile(r"^\|(?:\s*:?-+:?\s*\|)+$")
cell_border = re.compile(r"(?<!\\)\|")
fence_line = re.compile(r"^\s*(`{3,}|~{3,})(.*)$")


def table_cells(line):
    """Counts the cells of a table row; the closing bar is optional in Markdown."""
    return len(cell_border.findall(line)) - (1 if re.search(r"(?<!\\)\|$", line) else 0)


def check_tables(name, text):
    """Returns the broken tables of a Markdown page; an empty list when every table renders."""
    problems = []
    fence = None
    lines = [line.rstrip() for line in text.splitlines()]
    columns = 0
    for number, line in enumerate(lines, 1):
        marker = fence_line.match(line)
        if fence is None and marker:
            fence = marker.group(1)
        elif fence is not None and marker and marker.group(1)[0] == fence[0] and len(marker.group(1)) >= len(fence) and not marker.group(2).strip():
            fence = None
        if fence is not None or not line.startswith("|"):
            columns = 0
            continue
        if columns == 0:
            if number >= len(lines) or not table_delimiter.match(lines[number]):
                problems.append(f"{name}:{number}: a table row without a header row directly above it")
            elif number + 1 >= len(lines) or not lines[number + 1].startswith("|"):
                problems.append(f"{name}:{number}: a table header without rows directly below it")
            columns = table_cells(line)
        elif table_cells(line) != columns:
            problems.append(f"{name}:{number}: {table_cells(line)} cells, the header has {columns} (write \\| for a bar inside a cell)")
    return problems


table_problems = []
for page in [root / "README.md", *sorted((root / "site").glob("*.md")), *sorted((root / "docs").glob("*.md"))]:
    table_problems += check_tables(page.relative_to(root), page.read_text(encoding="utf-8"))
if table_problems:
    raise SystemExit("\n".join(table_problems))

# Every page under site/ says which tagged build first carries what it describes (D-153, card P1.F9.5b). Under the title: a hidden
# marker "<!-- spo-feature: key, key -->" naming features (or provider:<key>), then the visible line "Available since `<version>`. Current
# pre-release: `<newest tagged build>`." for the earliest 'since' of those keys, or "Planned, not released yet" when none of them is in a build. The tagged builds are listed here,
# because a CI checkout may have no tags.
TAGGED_RELEASES = ("0.1.0-alpha.1", "0.1.0-alpha.2", "0.1.0-alpha.3", "0.1.0-alpha.4.1", "0.1.0-alpha.4.2", "0.1.0-alpha.5", "0.1.0-alpha.6", "0.1.0-alpha.7", "0.1.0-alpha.8", "0.1.0-alpha.9", "0.1.0-alpha.10", "0.1.0-alpha.11")
SITE_EXEMPT = {"index.md", "setup.md", "status.md", "comparison.md", "first-steps.md", "benchmarks.md"}
RELEASED_STATUSES = ("implemented", "tested", "provider-verified", "release-ready", "experimental")
feature_marker = re.compile(r"^<!-- spo-feature: ([a-z0-9_:, ]+) -->$")


def check_since(manifest, site):
    """Returns the problems of the 'since' map and of the pages under site/; an empty list when all agree."""
    problems = []
    since = manifest.get("since", {})
    for key, version in since.items():
        if key.startswith("provider:"):
            status = manifest["providers"].get(key.removeprefix("provider:"))
        else:
            status = manifest["features"].get(key)
        if status is None:
            problems.append(f"since.{key}: not a feature or provider in features.json")
        elif status not in RELEASED_STATUSES:
            problems.append(f"since.{key}: the status is {status}, so it cannot be in a build")
        if version not in TAGGED_RELEASES:
            problems.append(f"since.{key}: {version} is not a tagged release ({', '.join(TAGGED_RELEASES)})")
    for page in sorted(Path(site).glob("*.md")):
        if page.name in SITE_EXEMPT:
            continue
        lines = [line.strip() for line in page.read_text(encoding="utf-8").splitlines()]
        rest = [line for line in lines[1:] if line]
        marker = feature_marker.match(rest[0]) if rest else None
        if not lines or not lines[0].startswith("# ") or marker is None:
            problems.append(f"site/{page.name}: no '<!-- spo-feature: ... -->' marker under the title (or add the page to SITE_EXEMPT)")
            continue
        keys = [key.strip() for key in marker.group(1).split(",") if key.strip()]
        for key in keys:
            known = manifest["providers"] if key.startswith("provider:") else manifest["features"]
            if key.removeprefix("provider:") not in known:
                problems.append(f"site/{page.name}: marker names {key}, which is not in features.json")
        versions = sorted((since[key] for key in keys if key in since), key=TAGGED_RELEASES.index)
        expected = f"Available since `{versions[0]}`. Current pre-release: `{TAGGED_RELEASES[-1]}`." if versions else "Planned, not released yet"
        actual = rest[1] if len(rest) > 1 else ""
        if actual != expected:
            problems.append(f"site/{page.name}: the line under the marker must be '{expected}', found '{actual}'")
    return problems


since_problems = [p for p in check_since(capabilities, root / "site")]
if since_problems:
    raise SystemExit("\n".join(since_problems))

# The rule also fails where it should: a fixture with a page without the line, a page with a wrong line and a bad 'since' entry.
fixture = root / "scripts/fixtures/since-negative"
fixture_problems = check_since(json.loads((fixture / "features.json").read_text(encoding="utf-8")), fixture / "site")
for expected_problem in ("site/no-line.md: the line under the marker", "site/no-marker.md: no '<!-- spo-feature", "site/wrong-line.md: the line under the marker must be 'Planned, not released yet'",
                         "since.alpha_feature: 0.1.0-alpha.12 is not a tagged release", "since.unknown_feature: not a feature", "since.planned_feature: the status is planned"):
    if not any(problem.startswith(expected_problem) for problem in fixture_problems):
        raise SystemExit(f"The 'since' rule did not report '{expected_problem}' on {fixture.relative_to(root)}: {fixture_problems}")
if any("good.md" in problem for problem in fixture_problems):
    raise SystemExit(f"The 'since' rule reported the valid fixture page: {fixture_problems}")

# Comparison benchmark isolation (D-139, card P1.F13.1a): FrankenSPO.slnx and root Directory.Packages.props
# never name a comparison project or a comparison-only package.
ALLOWED_SHARED_COMPARISON_PACKAGES = {
    "benchmarkdotnet",
    "dapper",
    "microsoft.data.sqlite",
    "microsoft.entityframeworkcore.sqlite",
    "microsoft.net.test.sdk",
    "xunit",
    "xunit.runner.visualstudio",
}
KNOWN_COMPARISON_ONLY_PACKAGES = {
    "linq2db",
    "nhibernate",
    "repodb",
    "repodb.sqlite.microsoft",
    "freesql",
    "freesql.provider.sqlite",
    "sqlsugarcore",
    "npoco",
    "system.data.sqlite",
    "system.data.sqlite.core",
}


def check_comparison_isolation(slnx_path, root_packages_path, comparison_packages_path):
    """Returns isolation violations for FrankenSPO.slnx and root Directory.Packages.props."""
    problems = []
    for project in ET.parse(slnx_path).getroot().iter("Project"):
        proj_path = (project.get("Path") or "").replace("\\", "/")
        lower = proj_path.lower()
        if "benchmarks/comparison/" in lower or lower.startswith("comparison/"):
            problems.append(f"{slnx_path.name}: references comparison project '{proj_path}'")

    comparison_only = set(KNOWN_COMPARISON_ONLY_PACKAGES)
    if comparison_packages_path.is_file():
        for pkg in ET.parse(comparison_packages_path).getroot().iter("PackageVersion"):
            name = (pkg.get("Include") or "").strip().lower()
            if name and name not in ALLOWED_SHARED_COMPARISON_PACKAGES:
                comparison_only.add(name)

    for pkg in ET.parse(root_packages_path).getroot().iter("PackageVersion"):
        raw = (pkg.get("Include") or "").strip()
        if raw.lower() in comparison_only:
            problems.append(f"{root_packages_path.name}: references comparison-only package '{raw}'")

    return problems


comparison_packages = root / "benchmarks/comparison/Directory.Packages.props"
isolation_problems = check_comparison_isolation(root / "FrankenSPO.slnx", root / "Directory.Packages.props", comparison_packages)
if isolation_problems:
    raise SystemExit("\n".join(isolation_problems))

comp_fixture = root / "scripts/fixtures/comparison-negative"
comp_fixture_problems = check_comparison_isolation(
    comp_fixture / "FrankenSPO.slnx",
    comp_fixture / "Directory.Packages.props",
    comparison_packages,
)
for expected_problem in (
    "FrankenSPO.slnx: references comparison project",
    "Directory.Packages.props: references comparison-only package 'linq2db'",
):
    if not any(problem.startswith(expected_problem) for problem in comp_fixture_problems):
        raise SystemExit(
            f"The comparison isolation rule did not report '{expected_problem}' on {comp_fixture.relative_to(root)}: {comp_fixture_problems}"
        )

# Feature comparison validation (D-96, card P1.F13.4a):
# - Every cell of another product with value != 'not verified' requires an https:// source link and YYYY-MM-DD checked_on date.
# - Frelis SPO's column matches docs/compatibility/features.json ('tested'/'provider-verified'/'release-ready' => 'yes', else 'no' with a note).
# - Generated site/comparison.md matches scripts/generate_comparison.py output.
COMPARISON_ALLOWED_VALUES = {"yes", "partly", "no", "not applicable", "not verified"}
COMPARISON_VERIFIED_SPO_STATUSES = {"tested", "provider-verified", "release-ready"}
COMPARISON_PARTIAL_SPO_STATUSES = {"implemented", "experimental"}
ISO_DATE_RE = re.compile(r"^\d{4}-\d{2}-\d{2}$")


def check_feature_comparison(comparison_data, features_manifest, generated_page_path=None):
    """Validates docs/compatibility/comparison.json against features.json and sourcing rules."""
    problems = []
    if comparison_data.get("schema_version") != 1:
        problems.append("comparison.json: schema_version must be 1")
    updated_on = comparison_data.get("updated_on") or ""
    if not ISO_DATE_RE.match(updated_on):
        problems.append(f"comparison.json: updated_on '{updated_on}' must be YYYY-MM-DD")

    products = comparison_data.get("products") or []
    product_ids = [p.get("id") for p in products]
    if "frelis-spo" not in product_ids:
        problems.append("comparison.json: products must include 'frelis-spo'")

    sections = comparison_data.get("sections") or []
    section_ids = {s.get("id") for s in sections}

    for idx, row in enumerate(comparison_data.get("rows") or []):
        feature = row.get("feature") or f"row[{idx}]"
        if row.get("section") not in section_ids:
            problems.append(f"comparison.json/{feature}: unknown section '{row.get('section')}'")

        cells = row.get("cells") or {}
        for pid in product_ids:
            if pid not in cells:
                problems.append(f"comparison.json/{feature}/{pid}: missing cell")
                continue
            cell = cells[pid]
            val = cell.get("value")
            if val not in COMPARISON_ALLOWED_VALUES:
                problems.append(f"comparison.json/{feature}/{pid}: invalid value '{val}'")
                continue

            if pid != "frelis-spo" and val != "not verified":
                source = (cell.get("source") or "").strip()
                checked = (cell.get("checked_on") or "").strip()
                if not source.startswith("https://"):
                    problems.append(f"comparison.json/{feature}/{pid}: value '{val}' requires an https:// source link")
                if not ISO_DATE_RE.match(checked):
                    problems.append(f"comparison.json/{feature}/{pid}: value '{val}' requires a YYYY-MM-DD checked_on date")
                if val == "partly" and not (cell.get("note") or "").strip():
                    problems.append(f"comparison.json/{feature}/{pid}: value 'partly' requires a note")

        fkey = row.get("frelis_spo_feature_key")
        spo_cell = cells.get("frelis-spo")
        if not fkey:
            problems.append(f"comparison.json/{feature}: missing frelis_spo_feature_key")
        elif spo_cell is not None:
            if fkey.startswith("provider:"):
                status = features_manifest["providers"].get(fkey.removeprefix("provider:"))
            else:
                status = features_manifest["features"].get(fkey)
            if status is None:
                problems.append(f"comparison.json/{feature}: frelis_spo_feature_key '{fkey}' not found in features.json")
            else:
                if status in COMPARISON_VERIFIED_SPO_STATUSES:
                    expected_val = "yes"
                elif status in COMPARISON_PARTIAL_SPO_STATUSES:
                    expected_val = "partly"
                else:
                    expected_val = "no"
                if spo_cell.get("value") != expected_val:
                    problems.append(
                        f"comparison.json/{feature}/frelis-spo: expected '{expected_val}' from features.json ({fkey}={status}), found '{spo_cell.get('value')}'"
                    )
                if expected_val in {"no", "partly"} and not (spo_cell.get("note") or "").strip():
                    problems.append(f"comparison.json/{feature}/frelis-spo: '{expected_val}' cell requires a note explaining the scope or unavailable status")

    if generated_page_path is not None:
        import sys as _sys
        if str(root / "scripts") not in _sys.path:
            _sys.path.insert(0, str(root / "scripts"))
        import generate_comparison
        expected_md = generate_comparison.render_markdown(comparison_data)
        if not Path(generated_page_path).is_file():
            problems.append(f"{generated_page_path}: missing generated comparison page")
        elif Path(generated_page_path).read_text(encoding="utf-8") != expected_md:
            problems.append(f"{Path(generated_page_path).relative_to(root)}: out of date with docs/compatibility/comparison.json")

    return problems


comparison_json_path = root / "docs/compatibility/comparison.json"
if not comparison_json_path.is_file():
    raise SystemExit("Missing docs/compatibility/comparison.json")
comparison_data = json.loads(comparison_json_path.read_text(encoding="utf-8"))
comparison_problems = check_feature_comparison(comparison_data, capabilities, root / "site/comparison.md")
if comparison_problems:
    raise SystemExit("\n".join(comparison_problems))

# Negative check: a non-verified cell without a source link must fail validation.
neg_data = {
    "schema_version": 1,
    "updated_on": "2026-11-22",
    "products": [
        {"id": "frelis-spo", "name": "Frelis SPO"},
        {"id": "efcore", "name": "EF Core"},
    ],
    "sections": [{"id": "querying", "title": "Querying"}],
    "rows": [
        {
            "section": "querying",
            "feature": "Database views",
            "frelis_spo_feature_key": "views",
            "cells": {
                "frelis-spo": {"value": "no", "source": "https://example.invalid/features.json", "checked_on": "2026-11-22", "note": "Planned"},
                "efcore": {"value": "no", "source": None, "checked_on": "2026-11-22"},
            },
        }
    ],
}
neg_problems = check_feature_comparison(neg_data, capabilities)
if not any("requires an https:// source link" in p for p in neg_problems):
    raise SystemExit(f"The feature comparison rule did not reject a 'no' cell without a source link: {neg_problems}")

# The two files are generated when the site is published, so they are never committed and never out of date; here only that they can be.
from generate_agent_docs import render_agent_docs

try:
    render_agent_docs(root / "site")
except ValueError as error:
    raise SystemExit(str(error))

if problem := check_reference():
    raise SystemExit(problem)

print("Frelis SPO repository validation passed")

if sys.argv[1:]:
    if sys.argv[1] != "--sample-smoke":
        raise SystemExit("Usage: python3 scripts/validate_repository.py [--sample-smoke [options]]")
    run_sample_smoke(sys.argv[2:])

# The shared conformance suites run on every provider, also where a provider's server is missing: a plain [Fact] or [Theory]
# there fails instead of skipping, so they use [ConformanceFact] and [ConformanceTheory] (the public CI has no SQL Server).
plain_fact = re.compile(r"^\s*\[(Fact|Theory)(\(|\])", re.MULTILINE)
for suite in sorted((root / "tests/Frelis.SPO.Tests.Conformance").rglob("*.cs")):
    if "/obj/" in suite.as_posix() or "/bin/" in suite.as_posix():
        continue
    if plain_fact.search(suite.read_text(encoding="utf-8")):
        raise SystemExit(f"{suite.relative_to(root)}: use [ConformanceFact] or [ConformanceTheory], not [Fact] or [Theory]")
