namespace Frelis.SPO.Security;

// Named rows for the projections of the security services. A projection into an anonymous type is bound by the trimmer-unsafe
// expression compiler; a named type with one constructor is bound by generated code and stays trim- and Native AOT-safe.
internal sealed record StoredRoleHash(string Name, string? CodeHash);

internal sealed record UserFlagRow(bool? MustChangePassword, bool? IsLocked);

internal sealed record UserLockRow(bool? IsLocked);

internal sealed record UserStampRow(Guid SecurityStamp);

internal sealed record UserStampActiveRow(Guid SecurityStamp, bool IsActive);

internal sealed record ContinuationUserRow(Guid SecurityStamp, bool IsActive, bool? IsLocked, bool? MustChangePassword);

internal sealed record AttemptStateRow(int FailedAttempts, DateTime? LockedUntilUtc);

internal sealed record FactorStateRow(Guid KeyId, byte[] EncryptedSecret, DateTime EnrollmentExpiresUtc, DateTime? ConfirmedUtc, long? LastAcceptedStep,
    Guid EnrollmentStamp);

internal sealed record FactorIdentityRow(Guid Id, Guid KeyId, DateTime? ConfirmedUtc);

internal sealed record RecoveryCodeStateRow(Guid KeyId, byte[] Digest, DateTime? UsedUtc);

internal sealed record PasskeyStateRow(string CredentialDigest, byte[] PublicKey, long SignatureCounter);
