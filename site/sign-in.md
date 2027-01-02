# Built-in sign-in

<!-- spo-feature: password_external_signin -->
Available since `0.1.0-alpha.6`. Current pre-release: `0.1.0-alpha.11`.

## Set up an ASP.NET Core host

For a new SQLite host, put the `.nupkg` files from the
[0.1.0-alpha.11 release](https://github.com/skvorc-dev/FrelisSPO/releases/tag/v0.1.0-alpha.11) in `frelis-packages`.
From its parent directory, outside the repository checkout, use the .NET 10 SDK to create the app and restore its packages. First save this
there as `nuget.config`:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="frelis" value="./frelis-packages" />
  </packageSources>
</configuration>
```

```bash
dotnet new web -n SignInHost -f net10.0
cd SignInHost
dotnet add package Frelis.SPO.Core --version 0.1.0-alpha.11
dotnet add package Frelis.SPO.Hosting --version 0.1.0-alpha.11
dotnet add package Frelis.SPO.Provider.SQLite --version 0.1.0-alpha.11
dotnet add package Frelis.SPO.Security --version 0.1.0-alpha.11
dotnet add package Frelis.SPO.Security.AspNetCore --version 0.1.0-alpha.11
```

Register the [built-in security middleware](security.md#aspnet-core-in-built-in-mode) with your model and cookie scheme.
Before testing password sign-in, provision a user through [built-in user administration](user-administration.md#first-administrator).
The onboarding sample there works on a temporary database, so run its steps with this host's model and connection string.
In the sign-in handler, inject `ISpoSecurity` from `Frelis.SPO.Security`. Use the tenant resolved by your host, or `null` for
an application without tenant mode.

## Verify credentials

Configure [password policy and hashing](password-policy.md) for a built-in model, then use
`ISpoSecurity.SignInWithPasswordAsync` to validate a password. For an external provider,
validate its assertion in the host and pass its verified provider and subject to
`SignInWithExternalAsync`. The external identity must already be linked to a built-in user
through [user administration](user-administration.md). A new external identity goes through
the application's onboarding flow. The host supplies the submitted user name and password, and obtains a replacement password when required.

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
the host. The first-factor sequence checks the [authenticator or recovery code](authenticator.md) before
password replacement and enrollment when the user has an enrolled factor. A [passkey](passkeys.md)
can satisfy the second-factor continuation or sign in independently. Since `0.1.0-alpha.7`: completing a passkey registration returns a
`SpoPasskeyRegistrationResult` (alpha.6 returned `SpoSignInResult`): `Registered` (the credential is stored) is reported separately from `SignIn` (the session was
granted or refused, and why), so a refusal after the commit never hides a stored passkey.

`SecondFactorRequired` does not always mean an authenticator code. With passkeys enabled, a user who has a passkey but no
confirmed authenticator and no recovery codes receives it too, and only the [passkey continuation](passkeys.md)
(`BeginPasskeySecondFactorAsync`, then `CompletePasskeySignInAsync`) can finish that sign-in. A host that implements only the
authenticator and recovery-code actions cannot sign such a user in, and repeated wrong-factor submissions spend continuation
attempts and advance the account lockout. Implement the passkey continuation before enabling passkeys, including passkey-only
enrollment.

## Token or cookie issuance belongs to the host

After a `Succeeded` result the host starts its own session. Since `0.1.0-alpha.7`: `SpoSecurityContext.SecurityStamp` is the stamp read when the context was issued, and
`SpoBuiltInIdentity.FromContext` turns the context into the identity that `ToClaims()` writes into the host's cookie:

Import `System.Security.Claims`, `Frelis.SPO.Security.AspNetCore`, `Microsoft.AspNetCore.Authentication`, and
`Microsoft.AspNetCore.Authentication.Cookies` at the top of the file that contains the sign-in handler.

```csharp
// result.Status == SpoSignInStatus.Succeeded
var identity = SpoBuiltInIdentity.FromContext(result.Context!)!;
await httpContext.SignInAsync(
    CookieAuthenticationDefaults.AuthenticationScheme,
    new ClaimsPrincipal(new ClaimsIdentity(identity.ToClaims(), CookieAuthenticationDefaults.AuthenticationScheme)));
```

Use the host’s configured [ASP.NET Core authentication cookie](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/cookie?view=aspnetcore-10.0) over HTTPS, with `HttpOnly` and `Secure` enabled. With the middleware in
[built-in mode](security.md#aspnet-core-in-built-in-mode) every request then checks the user and the stamp again. In alpha.6 the host implements its own session validation using the security service; the built-in middleware and identity helpers above are available since `0.1.0-alpha.7`.

## Lockout and continuations

The fifth qualifying password failure locks password sign-in for 15 minutes. During that time a correct password gets the same
`Failed` result as a wrong one, so the lock confirms no guess. Attempts during the lock are not counted and do not move its end. An
administrator's lock answers a password sign-in with `Failed` too. Show one text for every `Failed` result, for example "wrong name or
password, or the account is locked for the moment". The audit entry of a password attempt on a locked account says
`SignInFailed: account locked`, so the host can find out. `LockedOut` is returned only to an external identity: for an administrator's
lock, or for a temporary lock when the next step would check a code.

The temporary lock blocks new password sign-ins and the steps that check a code (authenticator and recovery codes, enrollment). Anyone
who knows a user name can cause it, so it does not end sessions, and passkey and external sign-in still work (they leave the lock in
place). An administrator's lock, deactivation and a changed security stamp do end sessions.

A wrong password receives the same `Failed` result as an unknown
identity. Password verification uses bounded Argon2id work
and a fixed-time tag comparison. An eligible credential cost upgrade happens only after the account checks succeed and does not revoke existing sessions or log a password change. Since `0.1.0-alpha.7`, the upgraded hash is computed before the write transaction opens, so the Argon2id work does not hold the row lock or the database write lock; the transaction applies it only if the stored hash and the account are still the verified ones. A qualifying failure is persisted in its own short transaction
after the response status has been selected.

A password-change continuation is tenant-bound, tied to the user's security stamp and expires
after five minutes. It is consumed once across instances. Five rejected password replacements
use it up. The new password must differ from the current one. Treat its token as a credential. The database stores only its hash. The internal challenge hash and access stamp are excluded from export and audit values; sign-in state and challenges have no non-system read grant. An administrator
lock, deactivation or stamp rotation makes the continuation unusable.

Use `CreateContextAsync` only from a server that has independently verified a credential and its
stamp. It refuses unknown or inactive users, users locked by an administrator, stale stamps, and disallowed companies.

## A failing change sink after a commit

Available since `0.1.0-alpha.7`. A credential or security change is durable once its transaction commits. If a security change sink of the host (`UseSecurityChangeSink`) or another
after-commit hook then throws, the sign-in and password calls still return their committed result (a password change, a passkey registration, a
second-factor step): the change is not rolled back and not retried, and the host's other sinks still ran. The failure is not lost: the
package emits the trace event `SpoTraceEvent.SecurityChangeSinkFailed` (2202, Warning, logger `Frelis.SPO.Security`) with the number of failures and
their exception types, never a message or a value. Watch for it and repair the sink's own state (for example, invalidate the host cache again);
do not repeat the credential operation.

The event is emitted only through the trace of the model definition, the one `SpoModelBuilder.UseTrace(trace)` sets and `SpoSecurity.Create` reads.
Without a trace there, or with an inactive one, nothing is emitted. The logger that `AddSpo` installs is attached to the data layer, not to the
model definition, so it does not carry event 2202 on its own. A host that relies on this signal calls `UseTrace` on the model with a trace it
monitors (for example one that writes to its logger); otherwise the failure of a sink is lost.

## Host request limits

The host owns the HTTP authentication endpoints, resolves the tenant and must apply per-source request limits across password, external sign-in and continuation requests, independently of the submitted user name. Keep HTTP request bodies out of logs. The package bounds credential work and applies per-account lockout; it does not receive a verified client source address. Unknown and known failed identities share the same public failure status and bounded password work, but the account state and audit operations can take different time.

## Auditing and migration

When audit storage is configured, the authentication log records the stable event kind and, when
known, the user's key. Failed password-change continuations, busy verification and attempts blocked by
lockout are recorded as generic sign-in failures; the lockout event itself records entry into lockout.
The log excludes supplied names for unknown users, password contents, provider subject values and continuation tokens. A security administration event (password changed, administrator lock, login removed,
settings changed, seeding) is written in the same transaction as its change: a failed event write rolls the change back, and a commit that
fails or is rolled back by an outer transaction leaves no event. Events about an answer, a rejected sign-in or entry into lockout, are best
effort: a failed write never replaces the answer, and a committed `Succeeded` result is returned even when its event could not
be written. The last-sign-in time is stamped once the context was issued. Handlers of `Committing` on system ObjectSpaces must not
exclude security rows; a sign-in unit whose rows were not written is rolled back with `SPO1299`. Deleting a user deletes its sign-in state and continuations in the same commit.

Sign-in keeps lockout and the last successful sign-in in `spo_user_state` and continuations in `spo_security_challenge`. To add
them to an older database, see [the security table upgrade](user-administration.md#upgrade-a-database-from-010-alpha5).
