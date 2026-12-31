# Released database fixtures

The seeder uses the packages attached to the official Frelis SPO GitHub release. Compile `Seed.cs` and `UpgradeFixtureModel.cs`
in an isolated .NET 10 console project against the exact release of Core, Security and all three provider packages. The only other
packages required are those already listed as dependencies in the release packages.

Run the seeder with the provider name and a connection string for an empty disposable fixture database. The provider names
are `sqlite`, `postgresql` and `sqlserver`. Seed in the release process before opening the database with a newer version.
Keep the provider's plain SQL export, including schema, data and migration history. Put each verified export in `Fixtures`,
named for its provider and release, such as `sqlite-alpha.8.sql`.

The model contains a protected value, a stored file, an already deleted row, an allocated sequential number and a many-to-many link.
The seeder installs a role and verifies the historic audit seal against the same fixture key the upgrade checks provide.
These are synthetic records for tests.

The alpha.6 records were written by the packages from tag `v0.1.0-alpha.6` at
`715de8a5a5fc8c279394fc96e08f0b09eaeaacbf`. For that version, seed the company-owned records and file in a system
ObjectSpace restricted to the fixture tenant and company. Set the company on the records and file before saving.
Add the company-scoped many-to-many link in a separate ObjectSpace using the same model with `SpoAuditLevel.Basic`
and `SpoSchemaMode.CheckOnly`. The alpha.6 writer could save that link but could not audit it at `Changes` or `Values`.
Return to the `Values` model to read the link, the protected value, and the file, then seal and verify the audit before exporting.
