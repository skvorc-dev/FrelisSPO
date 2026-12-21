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

The sample uses company mode together with `Values` auditing. On main (ships with `0.1.0-alpha.7`), a company-owned business row and its link changes are audited under the company of the actual row, including when a system administrator saves work for several active companies. See [company-owned audit entries](../../site/audit.md#company-owned-changes). On main, the audit APIs accept sub-microsecond UTC time boundaries consistently across providers. Ordinary audit readers must also have unrestricted read access to both endpoint classes of a link entry.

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

Show the recovery codes once through the same private UI. Regenerating recovery codes rotates the security stamp, so the existing context expires. On main (ships with `0.1.0-alpha.7`), `RegenerateRecoveryCodesWithContextAsync` can return the new codes with a fresh context. Later sign-ins with this
authenticator require `CompleteWithTotpAsync` or `CompleteWithRecoveryCodeAsync`.

For a browser-hosted sign-in after onboarding, see the [passkey guide](../../site/passkeys.md) for relying-party configuration and enrollment.

The onboarding sample uses `SpoAuditLevel.Values`. On main (ships with `0.1.0-alpha.7`), a model opting into `SpoAuditLevel.Reads` also records local bounded queries, materialized association and delayed loads, and refreshes under the reader’s context. See [audit](../../site/audit.md#level-reads).
