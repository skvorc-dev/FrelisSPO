# Security policy

Frelis SPO has not yet published a production-ready release. Report suspected vulnerabilities privately through
[GitHub private vulnerability reporting](https://github.com/skvorc-dev/FrelisSPO/security/advisories/new); do not
expose them, credentials, or sensitive data in public issues.

Supported versions: none yet (pre-release); production releases only on an LTS .NET (see roadmap).

Security requirements include parameterized SQL values, validated identifiers, explicit raw SQL trust boundaries, mandatory enforcement of declared tenant/row/field restrictions, and fail-closed unsupported mappings. Requirements are not claims that the implementation exists.

Key handling: personal-data and privacy fields are encrypted with AES-256-GCM under keys that Frelis SPO derives from a root key per tenant. The root key is supplied by the application and is not stored by Frelis SPO unless the application chooses the database option (then the roots live in the database, wrapped by a server key if one is configured); a lost root key means lost data, and keys, plain values and ciphertext are never written to logs or exceptions. Report suspected weaknesses in the cryptography (the construction, a key leak, a nonce or associated-data mistake) through the same private channel as any vulnerability, and mark the report "cryptography" so it is read first.

## Verifying a downloaded package

Releases from `0.1.0-alpha.8` on carry, next to the packages, a software bill of materials
(`frelis-spo-<version>.spdx.json`, SPDX 2.3) and `SHA256SUMS.txt`. Earlier releases have no bill of materials and no
attestation. The packages are **attested, not author-signed**: a build provenance attestation records which workflow,
repository, commit and tag produced a file.

Download the files you need and `SHA256SUMS.txt` from the release into one folder, then check the checksums:

```bash
sha256sum --check --ignore-missing SHA256SUMS.txt
```

It must print `OK` for **each** file you downloaded: a file that the list does not name, for example a renamed one, is skipped without a word.

The checksum shows that a file arrived intact, not who built it. For that, verify the attestation of each file with a
current [GitHub CLI](https://cli.github.com/), replacing `<version>` with the release's version:

```bash
gh attestation verify Frelis.SPO.Core.<version>.nupkg \
  --repo skvorc-dev/FrelisSPO \
  --signer-workflow skvorc-dev/FrelisSPO/.github/workflows/release.yml \
  --source-ref refs/tags/v<version>
```

The same command verifies the bill of materials. Keep `--source-ref`: with it, a file passes only
when the release workflow built it from the tag of that version. It does not say that the file was published, so take the
files from the release page. Do not use a file that fails either check, and report it
through the private channel above.

## Audit trail threat model

The audit trail uses SHA-256 canonical entry hashes, keyed HMAC-SHA256 chained seals, and (on PostgreSQL) an append-only guard trigger (`SPO1381`). The trigger stops bugs and casual SQL, not a database administrator; production deployments should separate migration (owner) and runtime (`INSERT`/`SELECT`) database roles and store tenant root keys outside the database. Database write privileges alone are enough to remove the newest entries with their seals, or to delete all seals so that a rewritten log is sealed again; with the sealing key any chain can be forged. Both can be noticed only when the number and hash of the newest seal are regularly stored outside the database.
