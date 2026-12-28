# Passkeys

<!-- spo-feature: passkey_sign_in -->
Available since `0.1.0-alpha.6`. Current pre-release: `0.1.0-alpha.10`.

Passkeys are available to built-in users when the model sets an RP ID and HTTPS origins. The browser
uses [WebAuthn](https://www.w3.org/TR/webauthn-3/) to register a discoverable credential or prove
possession of one. Configure the DNS name the application controls and list each permitted origin.

```csharp
builder.UseSecurity(SpoPasswordPolicy.Default, options =>
    options.Passkeys("example.com", "https://login.example.com"));
```

## Register a passkey

1. Call `BeginPasskeyRegistrationAsync` with the signed-in user's sealed context. If built-in sign-in
   returned `EnrollmentRequired`, call `BeginRequiredPasskeyRegistrationAsync` with the tenant and its continuation.
2. Send `OptionsJson` to the browser. Pass it through
   `PublicKeyCredential.parseCreationOptionsFromJSON` and call `navigator.credentials.create` with those public-key options.
3. Post the credential JSON from `credential.toJSON()` with the separate continuation. Pass both to
   `CompletePasskeyRegistrationAsync`. In alpha.6 the method returns `SpoSignInResult`. Since `0.1.0-alpha.7`, the result is `SpoPasskeyRegistrationResult` and reports two things separately, like `UserManager` and `SignInManager` in ASP.NET Core Identity: `Registered` is true once the credential is stored, and `SignIn` says whether a session was granted. On `SignIn.Status` of `Succeeded`, use its context, which carries the new security stamp. If `Registered` is true but the sign-in was refused (the status is `Failed` with the reason `SessionRefused`, for example because the account was locked in between), the passkey stays stored: do not ask the user to register again, ask them to sign in.

The user verifies themselves on the authenticator. The server stores its public key, credential identifier,
model identifier and signature counter. Registration asks for attestation mode `none`.
`RemovePasswordOnPasskey()` removes the user's stored password after successful registration.
The default keeps it.

## Sign in with a passkey

Call `BeginPasskeySignInAsync(tenantId, sourceKey)` to start a discoverable sign-in. The browser selects a credential
for the relying party, and user verification is mandatory. When password sign-in returns
`SecondFactorRequired`, `BeginPasskeySecondFactorAsync` accepts its continuation and supplies the enrolled
credentials for that user. The password already proves the knowledge factor, so second-factor assertions prefer authenticator user verification and can use proof of possession without another PIN or biometric. Pass the options through
`PublicKeyCredential.parseRequestOptionsFromJSON` and call `navigator.credentials.get`. Submit the
credential JSON and pending handle to `CompletePasskeySignInAsync` in the same tenant.

Administrator locks and account deactivation block passkey sign-in. The temporary lockout after failed passwords does not; it only
stops a passkey used as the second step of a password sign-in. `ISpoUserService.RemovePasskeysAsync` removes a user's passkeys. A verified discoverable assertion honors the user's required password change before a context is issued. Two zero signature counters are valid
for a synced credential. If either counter is nonzero, the signature must advance the stored count.

## Challenge handling

Resolve the tenant at the host and apply HTTP request rate limits at its public sign-in endpoints. The host supplies a stable opaque `sourceKey` (up to 256 characters) from trusted request context, shared across service instances for the same source. The raw key is not stored. A discoverable challenge lasts five minutes, has five attempts and counts toward both eight active requests per source and 256 per tenant. Bound user challenges remain limited to one outstanding challenge per purpose and cannot outlive their parent continuation.
The continuation and its browser options belong to that tenant. Keep the continuation out of logs and
post it back only to the sign-in endpoint.

The security audit records `PasskeyRegistered` and `PasskeyCloneSuspected` when audit storage is configured.
`PasskeyRegistered` is written in the registration's own transaction, so a failed write rolls the credential back. The
registration also verifies in that transaction that the credential, the rotated stamp and any password removal were stored, and
fails with `SPO1299` if a host `Committing` handler excluded one. `PasskeyCloneSuspected` and the `LockedOut` event of a rejected
assertion are best effort: they are written after the attempt committed, and a failed write never replaces the result.
It omits raw WebAuthn responses and continuations. An older database gets the credential and
challenge tables with [the security table upgrade](user-administration.md#upgrade-a-database-from-010-alpha5).
