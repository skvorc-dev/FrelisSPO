# Security policy

Frelis SPO has not yet published a production-ready release. Report suspected vulnerabilities privately through
[GitHub private vulnerability reporting](https://github.com/skvorc-dev/FrelisSPO/security/advisories/new); do not
expose them, credentials, or sensitive data in public issues.

Supported versions: none yet (pre-release); production releases only on an LTS .NET (see roadmap).

Security requirements include parameterized SQL values, validated identifiers, explicit raw SQL trust boundaries, mandatory enforcement of declared tenant/row/field restrictions, and fail-closed unsupported mappings. Requirements are not claims that the implementation exists.

Key handling: personal-data and privacy fields are encrypted with AES-256-GCM under keys that Frelis SPO derives from a root key per tenant. The root key is supplied by the application and is not stored by Frelis SPO unless the application chooses the database option (then the roots live in the database, wrapped by a server key if one is configured); a lost root key means lost data, and keys, plain values and ciphertext are never written to logs or exceptions. Report suspected weaknesses in the cryptography (the construction, a key leak, a nonce or associated-data mistake) through the same private channel as any vulnerability, and mark the report "cryptography" so it is read first.

## Audit trail threat model

The audit trail (D-92) uses SHA-256 canonical entry hashes, keyed HMAC-SHA256 chained seals, and (on PostgreSQL) an append-only guard trigger (`SPO1381`). The trigger stops bugs and casual SQL, not a database administrator; production deployments should separate migration (owner) and runtime (`INSERT`/`SELECT`) database roles and store tenant root keys outside the database. Anyone possessing both database write privileges and the sealing key can rewrite history unless seal hashes are anchored externally.
