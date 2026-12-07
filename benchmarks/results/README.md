# Comparison Benchmark Results Layout

This directory holds the raw and summarized output of the comparison benchmark suite (`benchmarks/Comparison.slnx`, card P1.F13.2, D-96).

## Directory Layout

Each release or run set is stored under `benchmarks/results/<release>/`:

```text
benchmarks/results/<release>/
├── environment.json               # Hardware, OS, .NET SDK, database server, and pinned NuGet package versions
├── summary.md                     # Generated Markdown tables (medians, ratios to ADO.NET baseline, allocations, spread)
├── sqlite/
│   ├── correctness.json           # Pre-timing CorrectnessCheck verdict per subject and scenario
│   ├── results.json               # Timing samples (nanoseconds) and allocated bytes per scenario and subject
│   └── BenchmarkDotNet.Artifacts/ # Raw BenchmarkDotNet JSON/Markdown reports (when run with --full)
├── postgresql/
│   ├── correctness.json
│   ├── results.json
│   └── BenchmarkDotNet.Artifacts/
└── sqlserver/
    ├── correctness.json
    ├── results.json
    └── BenchmarkDotNet.Artifacts/
```

## Rules

- No connection strings, passwords, hostnames, or machine-specific file paths may appear in any committed file under `benchmarks/results/`.
- Every timed subject must pass `CorrectnessCheck` against the hand-written `adonet` baseline first; a subject that fails correctness is omitted from timing.
- Scenarios or database providers that a library does not support are recorded as `not available` with a reason, never faked with a workaround.
- Regenerate `summary.md` from a release folder with:

```bash
python3 benchmarks/tools/summarize_comparison.py \
  --input benchmarks/results/<release> \
  --output benchmarks/results/<release>/summary.md
```
