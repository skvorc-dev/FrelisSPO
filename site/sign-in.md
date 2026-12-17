# Built-in sign-in

<!-- spo-feature: password_external_signin -->
Planned, not released yet

Configure [password policy and hashing](password-policy.md) for a built-in model, then use
`ISpoSecurity.SignInWithPasswordAsync` to validate a password. For an external provider,
validate its assertion in the host and pass its verified provider and subject to
`SignInWithExternalAsync`. The external identity must already be linked to a built-in user
through [user administration](user-administration.md). A new external identity goes through
the application's onboarding flow.

```csharp
var result = await security.SignInWithPasswordAsync(tenantId, userName, password, cancellationToken);
if (result.Status == SpoSignInStatus.PasswordChangeRequired)
{
    result = await security.CompletePasswordChangeAsync(
        tenantId, result.Pending!, replacementPassword, cancellationToken);
}
if (result.Status == SpoSignInStatus.Succeeded)
{
    var context = result.Context!.WithCompany(companyId);
    // Open a company-scoped ObjectSpace using this context.
}
```

Outside company mode, use the returned context directly. Token or cookie issuance belongs to
the host. The first-factor sequence reserves the second-factor stage before password replacement
and enrollment. Authenticator, recovery-code and passkey enrollment are separate features.

## Lockout and continuations

The fifth qualifying password failure locks access for 15 minutes. A correct password receives
`LockedOut` during that period. A wrong password receives the same `Failed` result as an unknown
identity and leaves the existing deadline intact. Password verification uses bounded Argon2id work
and a fixed-time tag comparison. An eligible credential cost upgrade happens only after the account checks succeed and does not revoke existing sessions or log a password change. A qualifying failure is persisted in its own short transaction
after the response status has been selected.

A password-change continuation is tenant-bound, tied to the user's security stamp and expires
after five minutes. It is consumed once across instances. Five rejected password replacements
use it up. Treat its token as a credential. The database stores only its hash. The internal challenge hash and access stamp are excluded from export and audit values; sign-in state and challenges have no non-system read grant. An administrator
lock, deactivation or stamp rotation makes the continuation unusable.

Use `CreateContextAsync` only from a server that has independently verified a credential and its
stamp. It refuses unknown, inactive or locked users, stale stamps, and disallowed companies.

## Host request limits

The host owns the HTTP authentication endpoints, resolves the tenant and must apply per-source request limits across password, external sign-in and continuation requests, independently of the submitted user name. Keep HTTP request bodies out of logs. The package bounds credential work and applies per-account lockout; it does not receive a verified client source address. Unknown and known failed identities share the same public failure status and bounded password work, but the account state and audit operations can take different time.

## Auditing and migration

When audit storage is configured, the authentication log records the stable event kind and, when
known, the user's key. Failed password-change continuations, busy verification and attempts blocked by
lockout are recorded as generic sign-in failures; the lockout event itself records entry into lockout.
The log excludes supplied names for unknown users, password contents, provider subject values and continuation tokens. A security administration event is written after its
triggering commit succeeds.

Upgrade older built-in models with the additive schema update in `spo.security`. It creates
`spo_user_state` for lockout and last successful sign-in, and `spo_security_challenge` for continuations.
