# Built-in user administration

<!-- spo-feature: user_administration -->
Available since `0.1.0-alpha.6`. Current pre-release: `0.1.0-alpha.11`.

`ISpoUserService` stages changes to built-in users in a local, persistent root ObjectSpace.
Use `SpoSecurity.CreateUserService(definition)` or resolve it after `AddSpoSecurity()`.
Each method has a synchronous and an asynchronous form. Commit or roll back the supplied
ObjectSpace when the unit of work is complete.

The administrative role or the named operation `security.manage` authorizes changes in
scope. User changes and external login changes require tenant-wide authorization.
Company and role assignments use the target company. Only administrators can assign or
remove administrative roles, change the credentials of their holders, or change their company and role assignments. The commit
rechecks permissions against stored roles, including staged deletions, and rotates the user's security stamp when
access changes. Use the user service for administrator lock and unlock operations in non-system ObjectSpaces. Administrator locks prevent context issuance until unlocked.

## Primary factors and password modes

Create a user with a password that meets the tenant policy, or link a verified external
identity in the same ObjectSpace before committing. A commit that would leave a user
without a primary factor fails with `SPO1372` when the user was created through the user service.
When your model configures a password policy or a `PasswordLogin` mode, every created user is checked, so creating a user directly
without a password or external login also fails with `SPO1372`. Only a model that configures neither leaves a user created by other
code unchecked at creation. When replacing the only external login,
stage the replacement and removal in a single commit.

Configure `PasswordLogin` with one of these modes.

- `Enabled` permits both a password and an external login. It is the default when you configure a password policy.
- `Disabled` permits external logins. A built-in rules-only model without a password policy defaults to this mode.
- `DisabledWhenExternalLinked` clears the password and its replacement flag when an external identity is linked. The authorized operation can clear a withheld credential without reading its previous value.
  Setting a new password requires removing all external links in the same or an earlier unit of work.

The host verifies an external identity before linking it. The link identifies it by provider
and subject, with ordinal comparison on both. Accepted provider characters are ASCII
letters, digits, dot, underscore and hyphen. The subject is an opaque string. Credentials
and external identity values are excluded from parameter diagnostics, personal-data exports and audit values.
Use role names exactly as seeded or stored. The role and login tables remain internal to
the Security package.

## Compromised accounts

`SetPasswordAsync` replaces the password and ends the user's sessions. It does not remove passkeys or the second factor. Two more
methods do, with the same rights (only administrators for an administrator), a new security stamp and an audit entry:

- `RemovePasskeysAsync(space, user)` removes every passkey of the user. A user must keep a way to sign in, so give a user who has only
  passkeys a password first (`SPO1372`).
- `ResetSecondFactorAsync(space, user)` removes the authenticator enrollment and the recovery codes.

For a compromised account set a new password and call both.

## First administrator

Run the [SQLite onboarding sample](https://github.com/skvorc-dev/FrelisSPO/blob/main/samples/SpoExample.Onboarding/README.md). It seeds the
declared role, creates a user in a system ObjectSpace with an audit reason, requires password
replacement, and assigns the administrative role for each company in one commit.

A database made by `0.1.0-alpha.5` first needs the [security table upgrade](#upgrade-a-database-from-010-alpha5).

See [Password policy and hashing](password-policy.md) for password validation and work limits, and [built-in sign-in](sign-in.md) for verifying those credentials.

`ChangePassword` verifies the current secret for an active, unlocked account, refuses a new password equal to it (`SPO1376`) and requires tenant-wide user-management authority. It is an administrative operation. The host applies rate limits to its management endpoints; interactive sign-in attempts have their own account counters.

Login uniqueness checks do not materialize another user's login in the caller's ObjectSpace. Removing an unrelated or absent login is a no-op.

Account-lock changes also require the per-user commit invariant. System bulk assignment of the administrator-lock field is refused.

## Upgrade a database from 0.1.0-alpha.5

`Frelis.SPO.Security` ships no migrations. The new security columns and tables go into the next migration of your own
application, in your own stream (`app`), because the scaffolder compares your whole model, the package's classes included.

With built-in users the migration adds the columns `PasswordHash`, `MustChangePassword` and `IsLocked` to `spo_user`, the
password and MFA policy columns to `spo_security_settings`, and the tables `spo_user_login`, `spo_user_state`,
`spo_security_challenge`, `spo_login_state`, `spo_recovery_code` and `spo_passkey`. With an external identity it adds only the
settings columns. Every new column accepts null, and nothing is dropped.

**1. Keep a snapshot of the old schema.** If you have scaffolded migrations, it is the `.snapshot.json` file of the last one.
If you have none, export it while the application still references the `0.1.0-alpha.5` packages, and commit the file:

```csharp
File.WriteAllText("Migrations/Alpha5.snapshot.json", model.ExportSchemaSnapshot());
```

**2. Back up the database, update all Frelis SPO packages and rebuild.** Password sign-in needs the
[`UseSecurity` overload with a password policy](password-policy.md).

**3. Scaffold the migration** from the new model and the old snapshot. Use the version after your last migration, or 1 if you
have none:

```csharp
var previous = File.ReadAllText("Migrations/Alpha5.snapshot.json");
var result = SpoMigrationScaffolder.Scaffold(builder.Define(), provider, previous,
    new SpoMigrationScaffoldOptions { Version = 1, Name = "SecurityUpgrade" });
result.WriteFiles("Migrations");
```

Review the SQL script, then [register the migration](migrations.md#scaffold-the-next-migration) with `UseMigrations`. Changes of
your own classes since the snapshot are in the same migration.

**4. A database without migration history** (one that `CreateOrCheck`, the default, made) also needs the old snapshot as its
[baseline](migrations.md#adopt-an-existing-database). The baseline is version 1, so scaffold the migration as version 2, and
keep the baseline registered afterwards:

```csharp
var snapshot = File.ReadAllText("Migrations/Alpha5.snapshot.json");
builder.UseBaseline(new SpoBaselineRegistration("app", 1, "Alpha5", snapshot))
    .UseMigrations(migrations);
```

**5. Run the migrate step** on your application's data layer (`factory.MigrateAsync()`), then start with
`SchemaMode` `RequireCurrent`. If the model uses `RequireMfa`, the layer needs its
[tenant keys](authenticator.md) for the migrate step too.

**6. Give the users a way to sign in.** `0.1.0-alpha.5` stored no passwords, so no existing user has one. Set a password with
`ISpoUserService.SetPasswordAsync` (with `mustChangePassword: true` to make the user replace it) or link an external identity.
