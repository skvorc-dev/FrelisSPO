# Built-in user administration

<!-- spo-feature: user_administration -->
Available since `0.1.0-alpha.6`. Current pre-release: `0.1.0-alpha.7`.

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

## First administrator

Run the [SQLite onboarding sample](https://github.com/skvorc-dev/FrelisSPO/blob/main/samples/SpoExample.Onboarding/README.md). It seeds the
declared role, creates a user in a system ObjectSpace with an audit reason, requires password
replacement, and assigns the administrative role for each company in one commit.

For databases created before user administration, scaffold and apply the additive update in
the `spo.security` stream. It adds a nullable administrator-lock column to `spo_user` and
the `spo_user_login` table in built-in mode. Rebuild applications with classes derived from
`SpoUser` to refresh their source-generated metadata.

See [Password policy and hashing](password-policy.md) for password validation and work limits, and [built-in sign-in](sign-in.md) for verifying those credentials.

`ChangePassword` verifies the current secret for an active, unlocked account and requires tenant-wide user-management authority. It is an administrative operation. The host applies rate limits to its management endpoints; interactive sign-in attempts have their own account counters.

Login uniqueness checks do not materialize another user's login in the caller's ObjectSpace. Removing an unrelated or absent login is a no-op.

Account-lock changes also require the per-user commit invariant. System bulk assignment of the administrator-lock field is refused.
