# Contributing to Frelis SPO

Frelis SPO is in initial development, and its public API is not locked yet.

- **Ideas, suggestions and reports are welcome now.** Use the issue forms for bugs, documentation gaps and feature
  ideas. Ask usage and design questions in [Discussions](https://github.com/skvorc-dev/FrelisSPO/discussions).
  Every issue is read. See [Support](SUPPORT.md) for what to include in a report.
- **Pull requests open with the first developer preview** (`10.0.0-preview.1`), once the public API is locked. Until then
  the maintainers build the code themselves, so pull requests from outside contributors are closed with a short note.
  Please describe the change in an issue instead: a good idea in an issue counts just as much.

The rules below apply from `10.0.0-preview.1` on.

- **Sign off your commits** (`git commit -s`) to certify the [Developer Certificate of Origin](https://developercertificate.org/):
  you wrote the change or have the right to submit it under the MIT licence. PRs from forks are checked for it.
- Link your pull request to its issue. Maintain tests, public documentation, reproducible examples and the capability
  manifest alongside code changes.
- Run `dotnet restore FrankenSPO.slnx --locked-mode` to check the committed dependency hashes. The repository uses nuget.org
  for package restore, including on SDK installations that provide an offline library-packs directory.
- Run `scripts/test-mcp-package.sh` after changing the MCP tool: it packs the tool, installs it into a scratch folder and
  runs all its tests, as CI does. `dotnet build scripts/fixtures/mcp-model -c Release` builds the model fixtures alone.
- Respect MIT and record third-party dependency and source provenance in `THIRD-PARTY-NOTICES.md`.
- Do not submit private data, secret material or proprietary framework implementation code.
- **Clean room:** write your change from public documentation and your own work. Never use source code,
  packages, binaries or decompiled code of proprietary ORMs or application frameworks. Open-source code with a
  compatible licence is fine when its provenance is recorded in `THIRD-PARTY-NOTICES.md`.
- **Four languages:** every user-visible string lives in a `.resx` resource in four languages: `X.resx` (English, neutral),
  `X.de.resx`, `X.hr.resx` and `X.es.resx`, with the same keys and no empty values.
- **Checked in CI:** `scripts/validate_repository.py` fails when a language file or key is missing; keep placeholders such as `{0}` identical in every language.
- Messages never contain SQL text or values.
