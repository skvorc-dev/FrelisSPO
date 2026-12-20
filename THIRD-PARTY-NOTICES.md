# Third-party notices and provenance

## Adapted source

The optional Security assembly incorporates the portable Argon2id and BLAKE2b implementation from
[Bouncy Castle C# 2.7.0](https://github.com/bcgit/bc-csharp/tree/4007498b13582d90ee1eda5d9920c324428b98b3),
licensed under MIT, copyright 2000–2026 The Legion of the Bouncy Castle Inc.
The original notice is preserved in [LICENSE.txt](src/Frelis.SPO.Security/Passwords/Argon2Port/LICENSE.txt)
and included in the Security package. The adapted code uses .NET endian and rotation primitives, keeps
the scalar BLAKE2b path, runs Argon2 lanes synchronously, and clears working buffers, digest state and derived intermediate buffers after use.
Frelis supplies the PHC parser, cost limits, concurrency controls and password policy.

## NuGet packages

Licences were read from the `.nuspec` of each package on nuget.org. Versions are the ones in the project files;
the `SQLitePCLRaw.*` packages are transitive through `Microsoft.Data.Sqlite` and are listed with the version
restored into the build. The optional Security package lists the versions resolved for the Security build from its lock file; they are not versions fixed for consuming applications, whose own lock files show what they resolve. The declared MIT and ISC licenses of those dependencies were checked for use restrictions; none were found.

| Package | Version | Licence (SPDX) | Use |
|---------|---------|----------------|-----|
| `Fido2` | 4.3.3 | MIT | runtime (optional Security package, WebAuthn verification) |
| `Fido2.Models` | 4.3.3 | MIT | runtime (transitive through Fido2) |
| `NSec.Cryptography` | 26.4.0 | MIT | runtime (Security minimum for a patched native cryptography dependency) |
| `libsodium` | 1.0.22 | ISC | runtime (transitive native library through NSec.Cryptography) |
| `System.Formats.Cbor` | 9.0.24 | MIT | runtime (transitive through Fido2) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 10.0.16 | MIT | runtime (optional Security package) |
| `Microsoft.NET.ILLink.Tasks` | 10.0.16 | MIT | build only (Security trimming analyzer) |
| `Microsoft.Bcl.Memory` | 9.0.14 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Bcl.TimeProvider` | 8.0.1 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Configuration.Binder` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Diagnostics` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Diagnostics.Abstractions` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Http` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Logging` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Options` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Options.ConfigurationExtensions` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Primitives` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.IdentityModel.Abstractions` | 8.2.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.IdentityModel.JsonWebTokens` | 8.2.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.IdentityModel.Logging` | 8.2.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.IdentityModel.Tokens` | 8.2.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Configuration` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Configuration.Abstractions` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.DependencyInjection` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Extensions.Logging.Abstractions` | 9.0.0 | MIT | runtime (transitive through Fido2 in Security package) |
| `Microsoft.Data.Sqlite` | 10.0.14 | MIT | runtime (SQLite provider) |
| `SQLitePCLRaw.bundle_e_sqlite3` | 2.1.13 | Apache-2.0 | runtime (transitive, SQLite native bundle) |
| `SQLitePCLRaw.core` | 2.1.13 | Apache-2.0 | runtime (transitive, SQLite native bundle) |
| `SQLitePCLRaw.lib.e_sqlite3` | 2.1.13 | Apache-2.0 | runtime (transitive, SQLite native bundle) |
| `SQLitePCLRaw.provider.e_sqlite3` | 2.1.13 | Apache-2.0 | runtime (transitive, SQLite native bundle) |
| `Npgsql` | 11.0.0 | PostgreSQL | runtime (PostgreSQL provider) |
| `Microsoft.Extensions.Logging.Abstractions` | 11.0.0 | MIT | runtime (transitive through `Npgsql`) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 11.0.0 | MIT | runtime (transitive through `Npgsql`) |
| `System.Diagnostics.DiagnosticSource` | 11.0.0 | MIT | runtime (transitive through `Npgsql` logging) |
| `Microsoft.Extensions.Logging.Abstractions` | 10.0.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 10.0.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 10.0.14 | MIT | runtime (Hosting package) |
| `Microsoft.Extensions.Configuration.Abstractions` | 10.0.14 | MIT | runtime (Hosting package) |
| `Microsoft.Extensions.Primitives` | 10.0.14 | MIT | runtime (transitive through `Microsoft.Extensions.Configuration.Abstractions`) |
| `Microsoft.Extensions.Hosting.Abstractions` | 10.0.14 | MIT | runtime (Hosting package) |
| `Microsoft.Extensions.Logging.Abstractions` | 10.0.14 | MIT | runtime (Hosting package) |
| `Microsoft.Extensions.Diagnostics.Abstractions` | 10.0.14 | MIT | runtime (transitive through `Microsoft.Extensions.Hosting.Abstractions`) |
| `Microsoft.Extensions.FileProviders.Abstractions` | 10.0.14 | MIT | runtime (transitive through `Microsoft.Extensions.Hosting.Abstractions`) |
| `Microsoft.Extensions.Options` | 10.0.14 | MIT | runtime (transitive through `Microsoft.Extensions.Hosting.Abstractions`) |
| `Microsoft.Data.SqlClient` | 7.1.2 | MIT | runtime (SQL Server provider; the provider is in development) |
| `Microsoft.Data.SqlClient.Extensions.Abstractions` | 7.1.2 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Data.SqlClient.Internal.Logging` | 7.1.2 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Data.SqlClient.SNI.runtime` | 7.1.2 | Microsoft Software License Terms (not an open-source licence; `LICENSE.txt` in the package) | runtime (transitive through `Microsoft.Data.SqlClient`: the driver's native network library, used on Windows only) |
| `Microsoft.SqlServer.Server` | 1.0.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Bcl.Cryptography` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Extensions.Caching.Abstractions` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Extensions.Caching.Memory` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Extensions.Options` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.Extensions.Primitives` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.IdentityModel.Abstractions` | 8.16.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.IdentityModel.JsonWebTokens` | 8.16.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.IdentityModel.Logging` | 8.16.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.IdentityModel.Protocols` | 8.16.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.IdentityModel.Protocols.OpenIdConnect` | 8.16.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.IdentityModel.Tokens` | 8.16.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `System.Configuration.ConfigurationManager` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `System.Diagnostics.EventLog` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `System.IdentityModel.Tokens.Jwt` | 8.16.0 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `System.Security.Cryptography.Pkcs` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `System.Security.Cryptography.ProtectedData` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `System.Threading.RateLimiting` | 9.0.21 | MIT | runtime (transitive through `Microsoft.Data.SqlClient`) |
| `Microsoft.CodeAnalysis.CSharp` | 5.0.0 | MIT | build only (source generator with `PrivateAssets="all"`; also the generator test project) |
| `Microsoft.CodeAnalysis.PublicApiAnalyzers` | 5.6.0 | MIT | build only (enforces public API surface for `src/` projects with `PrivateAssets="all"`) |
| `Roslynator.Analyzers` | 5.1.0 | Apache-2.0 | build only (compiler analyzer with `PrivateAssets="all"` and `IncludeAssets="analyzers"`, excluded from distributed packages) |
| `Meziantou.Analyzer` | 3.0.357 | MIT | build only (compiler analyzer with `PrivateAssets="all"` and `IncludeAssets="analyzers"`, excluded from distributed packages) |
| `Microsoft.NET.Test.Sdk` | 18.11.0 | MIT | build/test only |
| `Microsoft.TemplateEngine.Authoring.TemplateVerifier` | 10.0.115 | MIT | test only (template snapshots); transitive packages are pinned in the template test lock file |
| `xunit` | 2.9.3 | Apache-2.0 | build/test only |
| `xunit.runner.visualstudio` | 4.0.1 | Apache-2.0 | build/test only |
| `Microsoft.Extensions.Configuration` | 10.0.14 | MIT | build/test only (Hosting tests); samples (transitive in `samples/SpoExample.Migrate`) |
| `Microsoft.Extensions.DependencyInjection` | 10.0.14 | MIT | build/test only (Hosting tests); samples (`samples/SpoExample.Migrate`) |
| `Microsoft.Extensions.Hosting` | 10.0.14 | MIT | build/test only (Hosting tests: the generic host of the startup check) |
| `Microsoft.AspNetCore.TestHost` | 10.0.15 | MIT | build/test only (MiddleTier tests: the in-process test server) |
| `Microsoft.Extensions.Configuration.Json` | 10.0.14 | MIT | samples only (`samples/SpoExample.Migrate`: reads `appsettings.json`) |
| `Microsoft.Extensions.Configuration.FileExtensions` | 10.0.14 | MIT | samples only (transitive through `Microsoft.Extensions.Configuration.Json`) |
| `Microsoft.Extensions.FileProviders.Physical` | 10.0.14 | MIT | samples only (transitive through `Microsoft.Extensions.Configuration.Json`) |
| `Microsoft.AspNetCore.Authentication.JwtBearer` | 10.0.14 | MIT | samples only (`samples/MiddleTier/Server`: the sample's own JWT sign-in; never a dependency of a FrankenSPO package) |
| `Microsoft.IdentityModel.*` (Abstractions, JsonWebTokens, Logging, Protocols, Protocols.OpenIdConnect, Tokens) | 8.19.2 | MIT | samples only (transitive through `Microsoft.AspNetCore.Authentication.JwtBearer`) |
| `Microsoft.Extensions.FileSystemGlobbing` | 10.0.14 | MIT | samples only (transitive through `Microsoft.Extensions.Configuration.Json`) |
| `BenchmarkDotNet` | 0.15.8 | MIT | benchmarks only (`benchmarks/Frelis.SPO.Benchmarks`) |
| `Dapper` | 2.1.89 | Apache-2.0 | benchmarks only (`benchmarks/Frelis.SPO.Benchmarks`) |
| `Microsoft.EntityFrameworkCore.Sqlite` | 10.0.16 (documentation tests and main benchmarks), 10.0.15 (comparison benchmarks) | MIT | documentation snippet tests and benchmarks only |

See the [security dependency review](docs/architecture/security-dependencies.md) for the passkey verifier
review and its transitive dependency graph.

## Planned source ports

Prepared for the SQL Server provider (the map of every piece is
[docs/architecture/sql-server-port-map.md](docs/architecture/sql-server-port-map.md)):

| Source | Commit | Licence | Planned use | State |
|--------|--------|---------|-------------|-------|
| EF Core, `src/EFCore.SqlServer/Storage/Internal/SqlServerTransientExceptionDetector.cs` | `16f8a8be5a0f60a5282dde05d438d4ed879082d3` | MIT | The list of transient SQL Server error numbers | not taken yet |

Read for reference only, no source taken: linq2db (MIT), FluentMigrator (Apache-2.0), DbUp (MIT), RepoDB (Apache-2.0),
and the other EF Core files the map names.
