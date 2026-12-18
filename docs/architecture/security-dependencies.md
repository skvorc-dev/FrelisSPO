# Security dependencies

**Status: tested, experimental.** The dependency review and local verification cover passkeys in the draft security stack.

## Passkeys

The Security package uses [Fido2 4.3.3](https://www.nuget.org/packages/Fido2/4.3.3) to parse WebAuthn messages
and verify registration and assertion ceremonies. The published package targets .NET 10 directly. It and
Fido2.Models are MIT-licensed and were built from
[commit 1f46c075](https://github.com/passwordless-lib/fido2-net-lib/tree/1f46c0757bbe8149bdf31b09b991e26c8fb72e8b).
The upstream 4.3.x release line actively fixes verifier and dependency issues. Keep following the
[upstream releases](https://github.com/passwordless-lib/fido2-net-lib/releases) and
[security advisories](https://github.com/passwordless-lib/fido2-net-lib/security/advisories).

The default dependency graph resolved NSec.Cryptography 25.4.0 and libsodium 1.0.20.1. The native package
predates the Ed25519 point validation fixes documented in the
[libsodium release history](https://github.com/jedisct1/libsodium/releases/tag/1.0.22-RELEASE).
The Security project sets [NSec.Cryptography 26.4.0](https://www.nuget.org/packages/NSec.Cryptography/26.4.0)
as its minimum, which installs libsodium 1.0.22. The .NET 10 review on 2026-12-15 restored this graph,
successfully verified an Ed25519 signature through the Fido2 verifier in a normal and a Linux Native AOT
consumer, and passed the transitive NuGet audit.
The project lock files carry the exact dependency graph and hashes, including Fido2.Models,
Microsoft.Bcl.Memory and TimeProvider, Microsoft.Extensions configuration, HTTP, DI, diagnostics, logging
and options, Microsoft.IdentityModel token helpers, and System.Formats.Cbor 9.0.24.

The Security package alone carries these references. The verifier is configured without a metadata service.
Credential parsing, origin and RP checks, signature verification, and the signature counter check stay in
the maintained library. The application provides the browser endpoints and applies its request rate limits
before invoking the security service. Evaluate a separately reviewed source port before changing that
dependency boundary. See [Third-party notices](../../THIRD-PARTY-NOTICES.md) for licenses.
