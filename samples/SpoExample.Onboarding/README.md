# Built-in user onboarding with SQLite

From the repository root, run:

```sh
dotnet run --project samples/SpoExample.Onboarding
```

The sample creates a temporary SQLite database, seeds the code-defined administrator role,
and creates the first active user in a system ObjectSpace with an audit reason. It requires
password replacement and assigns the administrative role in each company. The sample
completes the mandatory password replacement, checks both companies through the stored grants,
prints the result, and removes the database.

## Add an authenticator to a signed-in user

Set `RequireMfa(SpoMfaRequirement.Optional)` on the security model and configure
`UseTenantKeys(keys)` on the data layer, with the application's `ISpoTenantKeyProvider`.
After signing in, use the context returned by the sample to start enrollment.

```csharp
var enrollment = await security.BeginTotpEnrollmentAsync(signedIn, cancellationToken);
// Show enrollment.Secret only to the authenticated user. Ask their authenticator for a code.
// Confirm using the code supplied by the user.
var result = await security.ConfirmTotpEnrollmentAsync(
    tenantId, enrollment.Pending, authenticatorCode, cancellationToken);
if (result.Context is { } confirmed)
{
    var recoveryCodes = await security.RegenerateRecoveryCodesAsync(confirmed, cancellationToken);
    // Present recoveryCodes privately to the user.
}
```

Show the recovery codes once through the same private UI. Later sign-ins with this
authenticator require `CompleteWithTotpAsync` or `CompleteWithRecoveryCodeAsync`.

For a browser-hosted sign-in after onboarding, see the [passkey guide](../../site/passkeys.md) for relying-party configuration and enrollment.
