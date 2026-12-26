# Authenticator and recovery codes

<!-- spo-feature: authenticator_recovery -->
Available since `0.1.0-alpha.6`. Current pre-release: `0.1.0-alpha.8`.

Call `RequireMfa` in the built-in security model. Configure a tenant key provider on the bound
data layer with `UseTenantKeys` when enabling authenticators or recovery codes. Tenants may
strengthen the model's requirement through administrator-authorized settings.

| Requirement | Who needs an authenticator |
|---|---|
| `Off` | Enrollment is disabled unless the tenant applies a stronger policy. |
| `Optional` | Users may enroll. An enrolled authenticator is required at sign-in. |
| `RequiredForAdmins` | Anyone with an administrative role in any company must enroll. |
| `Required` | Everyone must enroll. |

Call `BeginTotpEnrollmentAsync` with the user's sealed context for voluntary enrollment. When
sign-in returns `EnrollmentRequired`, call `BeginRequiredTotpEnrollmentAsync` with its pending
handle. Give the returned Base32 secret privately to the user's authenticator and pass the
first code and the enrollment's pending handle to `ConfirmTotpEnrollmentAsync`. Enrollment
and its sign-in continuation share a five-minute deadline. Renewing a required enrollment keeps the original sign-in deadline; to restart after expiry, authenticate again.

Authenticator codes use HMAC-SHA-1, six digits and a 30-second step. Verification accepts one
step of clock tolerance in either direction for authenticator interoperability (a bounded three-step window), and requires a step newer than the last accepted one. Account and continuation attempt limits also apply. The tenant's purpose key protects the enrollment secret. [RFC 6238](https://www.rfc-editor.org/rfc/rfc6238.html)
defines the time-based profile, and [RFC 4226](https://www.rfc-editor.org/rfc/rfc4226.html) defines the truncation.

When sign-in returns `SecondFactorRequired`, call `CompleteWithTotpAsync` or
`CompleteWithRecoveryCodeAsync`. The latter accepts lowercase and hyphenated forms.
`RegenerateRecoveryCodesAsync` replaces the ten recovery codes for an enrolled user and
returns the new codes once. Deliver them privately and let the user save them before leaving
the page. Regeneration rotates the session stamp. Since `0.1.0-alpha.7`, `RegenerateRecoveryCodesWithContextAsync` returns the codes and a fresh context when the user still qualifies for one. The codes are returned even when context issuance is refused. Each code has a fresh salted Argon2id verifier of a user-bound keyed digest, using the bounded password-hashing service and its configured costs. Codes can be consumed once across instances. Any previously generated codes from development builds using the earlier verifier format must be regenerated.

Invalid codes during a valid continuation count toward sign-in lockout in the same transaction that records the continuation refusal. A busy hashing service returns a generic failure without consuming a code or advancing the counters. When the tenant key
cannot be opened, verification returns `Failed` with `FailureReason = KeyUnavailable`
and preserves both attempt counters. Password-only sign-in can continue for users whose
policy requires no authenticator.

`ExternalLoginMfa(SpoExternalLoginMfa.TenantChooses)` permits a tenant to decide whether
its verified external provider satisfies MFA. The tenant's default is disabled.
`Never` enforces local MFA at the model level whenever the user's policy requires it.

An authenticator and recovery codes are supplementary factors. The user must keep a password
or another primary factor. For example, an external-only user must add another primary factor
before removing the last external login.

Authenticator data is kept in the tables `spo_login_state` and `spo_recovery_code`; an older database gets them with
[the security table upgrade](user-administration.md#upgrade-a-database-from-010-alpha5). The tenant key chain creates the wrapped
security purpose key when enrollment first needs it. The audit trail records enrollment,
recovery-code regeneration and recovery-code use without credential values.

See [passkeys](passkeys.md) for a WebAuthn factor and discoverable sign-in.
