# Password policy and hashing

<!-- spo-feature: password_policy -->
Available since `0.1.0-alpha.6`. Current pre-release: `0.1.0-alpha.11`.

The optional Security package provides an Argon2id credential store and a policy for built-in users.
See [built-in user administration](user-administration.md) for managing credentials. See [built-in sign-in](sign-in.md) for password verification and lockout.

```csharp
var policy = new SpoPasswordPolicy(minimumLength: 18);
var definition = new SpoModelBuilder()
    .UseSecurity(policy, options => options.PasswordHashing())
    .Define();
```

`SpoPasswordPolicy.Default` allows 15 to 128 Unicode characters. You can require uppercase and lowercase
letters, digits, or symbols. Use `CheckPolicy` for validation. `GeneratePassword` returns a random password
within the policy's limits. The minimum cannot be set below eight characters and the maximum cannot be set below 64. Tenant settings can raise the minimum, lower the maximum within that floor or require
more character classes. Passwords are checked and encoded as their exact Unicode scalar sequence, including whitespace. Only administrators and trusted system ObjectSpaces may create, update or delete tenant security settings. Changes to settings advance the tenant's security version.

The default Argon2id cost is 64 MiB with three passes and one lane. Each hash has a fresh 16-byte salt
and a 32-byte tag. Verification accepts stored costs from 19 MiB and two passes (the [OWASP minimum](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html)) up to the configured caps, which default to
256 MiB and ten passes. Newly stored credentials must meet the configured model costs. An authorized update of the password-replacement flag can retain an unchanged credential within the verification bounds. A successful verification above the minimum but below the model costs requires a rehash using the verified password. An eligible cost upgrade happens only after the account checks succeed and retains the existing access stamp without recording a password change. A rehash never lowers a cost: each of memory and passes becomes the larger of the stored and the configured value. A stored credential below the minimum is refused and requires credential replacement through the application's recovery workflow.
Hash comparison uses the platform's fixed-time comparison. The verifier performs a dummy
derivation for unknown, inactive or disabled users.

By default, the hashing guard allows one active operation for each processor and queues at most four
additional operations per active slot. Queued work has two seconds to acquire a slot.
At the default hashing cost, active operations can use approximately 64 MiB each, in addition to
managed overhead. Verification of a hash at the ceiling can use up to 256 MiB per active operation.
Use `PasswordHashing` to fit those costs and the concurrency limits to the application.

Credential and policy fields are additive in the security schema. Scaffold an upgrade against
the previous schema snapshot and rebuild assemblies that derive from SpoUser. Password hashes are restricted to the security package and system
ObjectSpaces and excluded from subject exports, audit values and statement traces. Credential-required flags are writable only from system ObjectSpaces. The server validates credential changes and access-stamp rotation after application saving hooks, before writing the row, and stages the credential-change audit event on that final state.

Take a consistent database backup before the additive migration. An earlier binary in `CreateOrCheck` mode rejects the additional columns during schema validation. To roll back, restore the pre-upgrade backup and use the matching application build. `CheckOnly` can tolerate extra nullable or defaulted columns and tables, but it does not prove that the older binary enforces the newer credential policy. See [Existing databases](existing-databases.md).

Credential, replacement-flag and access-stamp changes require per-user validation; bulk assignment of these fields is refused even by a system ObjectSpace.
