#!/usr/bin/env python3
"""Check the provider-author member index against the Abstractions and Core API baselines."""

import argparse
import re
from pathlib import Path

START = "<!-- provider-contract-api:start -->"
END = "<!-- provider-contract-api:end -->"
ROOT = Path(__file__).resolve().parents[1]
ABSTRACTIONS = ROOT / "src" / "Frelis.SPO.Abstractions"
CORE = ROOT / "src" / "Frelis.SPO.Core"
REFERENCE = ROOT / "docs" / "architecture" / "providers.md"
SIGNATURE_OWNER = re.compile(
    r"^(?:(?:static|override|virtual|abstract|sealed|const) )*"
    r"Frelis\.SPO\.(?P<assembly>Abstractions|Core)\.(?P<section>\w+)\.(?P<type>\w+)"
)
MEMBER_TYPES = {
    "Data": {"ISpoRowReader", "ISpoRowWriter"},
    "Entities": {"SpoKeyValue"},
    "Exceptions": {
        "SpoCheckViolationException", "SpoConstraintViolationException", "SpoDeadlockException",
        "SpoForeignKeyViolationException", "SpoLockConflictException", "SpoLockTimeoutException",
        "SpoNotNullViolationException", "SpoSerializationException", "SpoTransientException",
        "SpoTransientLockException", "SpoTransientPhase", "SpoUniqueViolationException",
    },
    "Migrations": {"ISpoAdoptionReader"},
    "ObjectSpace": {"SpoIsolationLevel", "SpoLockMode"},
    "Query": {
        "SpoAggregate", "SpoAndPredicate", "SpoColumnComparisonPredicate", "SpoComparisonOperator",
        "SpoComparisonPredicate", "SpoConstantPredicate", "SpoGroupFunction", "SpoGroupOutput",
        "SpoGrouping", "SpoJoin", "SpoKeyInPredicate", "SpoNotPredicate", "SpoNullCheckPredicate",
        "SpoOrdering", "SpoOrPredicate", "SpoPredicate", "SpoQuery", "SpoStringMatchKind",
        "SpoStringMatchPredicate",
    },
}
CORE_DIAGNOSTICS = {("Data", "SpoValueException"), ("Query", "SpoQueryNotSupportedException")}
SECTIONS = (
    ("Providers", "Provider, connection and transaction contracts"),
    ("Entities", "Row keys"),
    ("ObjectSpace", "Transaction isolation and row locks"),
    ("Data", "Typed row access"),
    ("Schema", "Schema model"),
    ("Query", "Portable query model"),
    ("Migrations", "Adoption probes"),
    ("Exceptions", "Provider error mapping"),
    ("CoreDiagnostics", "Core value and query errors"),
)


def render_reference():
    groups = {name: [] for name, _ in SECTIONS}
    baselines = sorted(ABSTRACTIONS.glob("PublicAPI.*.txt")) + sorted(CORE.glob("PublicAPI.*.txt"))
    for path in baselines:
        for entry in path.read_text(encoding="utf-8").splitlines():
            match = SIGNATURE_OWNER.match(entry)
            if not match:
                continue
            section, owner = match.group("section", "type")
            if match.group("assembly") == "Core":
                if (section, owner) in CORE_DIAGNOSTICS:
                    groups["CoreDiagnostics"].append(entry)
            elif section in {"Providers", "Schema"} or owner in MEMBER_TYPES.get(section, ()):
                groups[section].append(entry.replace("Frelis.SPO.Abstractions.", ""))
    parts = []
    for section, title in SECTIONS:
        entries = "\n".join(sorted(groups[section]))
        if not entries:
            raise ValueError(f"No provider API entries found for {section}")
        parts.append(f"#### {title}\n\n\x60\x60\x60text\n{entries}\n\x60\x60\x60")
    return "\n\n" + "\n\n".join(parts) + "\n\n"


def check_reference():
    text = REFERENCE.read_text(encoding="utf-8")
    if text.count(START) != 1 or text.count(END) != 1:
        return "Provider contract member index boundaries are missing or duplicated."
    current, separator, _ = text.split(START, 1)[1].partition(END)
    if not separator or current != render_reference():
        return "Provider contract member index is out of date. Run python3 scripts/provider_contract_reference.py --write."


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write", action="store_true", help="Regenerate the member index.")
    if parser.parse_args().write:
        text = REFERENCE.read_text(encoding="utf-8")
        before, _, suffix = text.partition(START)
        _, _, after = suffix.partition(END)
        if text.count(START) != 1 or text.count(END) != 1 or END not in suffix:
            raise SystemExit("Provider contract member index boundaries are missing, duplicated or out of order.")
        REFERENCE.write_text(before + START + render_reference() + END + after, encoding="utf-8", newline="\n")
    elif problem := check_reference():
        raise SystemExit(problem)
