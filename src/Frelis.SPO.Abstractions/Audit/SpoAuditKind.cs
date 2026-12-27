namespace Frelis.SPO.Abstractions.Audit;

/// <summary>The kind of event recorded in a <c>spo_audit</c> row (D-92, card P1.F15.3).</summary>
/// <remarks>Experimental (D-64). Values are stored as integers in <c>spo_audit.kind</c> and never change.</remarks>
public enum SpoAuditKind
{
    /// <summary>A new entity row was inserted.</summary>
    Create = 1,

    /// <summary>An existing entity row was updated.</summary>
    Update = 2,

    /// <summary>An entity row was deleted (soft or hard).</summary>
    Delete = 3,

    /// <summary>A soft-deleted entity row was restored.</summary>
    Restore = 4,

    /// <summary>A soft-deleted entity row was permanently purged.</summary>
    Purge = 5,

    /// <summary>An entity row was reverted to an earlier audited state.</summary>
    Revert = 6,

    /// <summary>A many-to-many link row was added.</summary>
    LinkAdded = 7,

    /// <summary>A many-to-many link row was removed.</summary>
    LinkRemoved = 8,

    /// <summary>A save attempt was denied by a write gate or field access.</summary>
    Denied = 9,

    /// <summary>A database lock wait timed out.</summary>
    LockTimeout = 10,

    /// <summary>A schema migration ran.</summary>
    Migration = 11,

    /// <summary>An entity or model audit level changed.</summary>
    LevelChanged = 12,

    /// <summary>Work performed by a system ObjectSpace.</summary>
    SystemWork = 13,

    /// <summary>A tenant or subject encryption key was rotated.</summary>
    KeyRotation = 14,

    /// <summary>A tenant or subject encryption key was destroyed.</summary>
    KeyDestroyed = 15,

    /// <summary>A sequential number series was administered.</summary>
    NumberAdministration = 16,

    /// <summary>Protected values in the audit log were decrypted.</summary>
    AuditDecrypt = 17,

    /// <summary>The audit log's hashes and seals were verified.</summary>
    AuditVerify = 18,

    /// <summary>Old audit entries were purged.</summary>
    AuditPurge = 19,

    /// <summary>An application-defined custom audit event written via <see cref="ISpoAudit.Stage"/> or <see cref="ISpoAudit.WriteNowAsync"/>.</summary>
    Custom = 20,

    /// <summary>Personal data of a data subject was exported (D-94, step F17).</summary>
    PrivacyExport = 21,

    /// <summary>Personal data of a data subject was erased on request (D-94, step F17).</summary>
    PrivacyErase = 22,

    /// <summary>Processing of a data subject's personal data was restricted (D-94, step F17).</summary>
    PrivacyRestrict = 23,

    /// <summary>A processing restriction on a data subject was lifted (D-94, step F17).</summary>
    PrivacyLift = 24,

    /// <summary>A retention policy row was added or retired (D-94, card P1.F17.2).</summary>
    PrivacyPolicyChanged = 25,

    /// <summary>Personal data was erased by an automated retention run (D-94, step F17).</summary>
    PrivacyRetentionErase = 26,

    /// <summary>One row changed by a bulk <c>ExecuteUpdate</c> (card P1.F22.3). The statement loads no row, so the entry records no old values.</summary>
    BulkUpdate = 27,

    /// <summary>One row deleted (soft or hard) by a bulk <c>ExecuteDelete</c> (card P1.F22.3).</summary>
    BulkDelete = 28,

    /// <summary>One soft-deleted row removed for good by <c>ExecuteDelete(purge: true)</c> (card P1.F22.3).</summary>
    BulkPurge = 29,

    /// <summary>
    /// One raw SQL write, <c>ExecuteSql</c>, accepted as unaudited on audited tables (card P1.F22.4). One entry per statement: the tables, the reason,
    /// the rows affected and a hash of the statement text, never a value. The row values and keys changed are not recorded.
    /// </summary>
    RawWrite = 30,

    /// <summary>A built-in sign-in succeeded.</summary>
    SignIn = 31,

    /// <summary>A built-in sign-in failed.</summary>
    SignInFailed = 32,

    /// <summary>A user reached the sign-in failure limit.</summary>
    LockedOut = 33,

    /// <summary>A built-in user credential was replaced.</summary>
    PasswordChanged = 34,

    /// <summary>An identity was linked to a built-in user.</summary>
    LoginAdded = 35,

    /// <summary>An identity link of a built-in user was removed.</summary>
    LoginRemoved = 36,

    /// <summary>A built-in user was locked by an administrator.</summary>
    UserLocked = 37,

    /// <summary>An administrator lock on a built-in user was cleared.</summary>
    UserUnlocked = 38,

    /// <summary>A built-in user was deactivated.</summary>
    UserDeactivated = 39,

    /// <summary>Built-in security settings changed.</summary>
    SettingsChanged = 40,

    /// <summary>Security roles were seeded.</summary>
    SecuritySeed = 41,

    /// <summary>A built-in recovery code was consumed.</summary>
    RecoveryCodeUsed = 42,

    /// <summary>New built-in recovery codes replaced the previous set.</summary>
    RecoveryCodesRegenerated = 43,

    /// <summary>A user's authenticator enrollment was confirmed.</summary>
    MfaEnrolled = 44,

    /// <summary>A WebAuthn credential was registered for a built-in user.</summary>
    PasskeyRegistered = 45,

    /// <summary>A verified WebAuthn signature did not advance a supported signature counter.</summary>
    PasskeyCloneSuspected = 46,

    /// <summary>A WebAuthn credential of a built-in user was removed.</summary>
    PasskeyRemoved = 47,

    /// <summary>The authenticator and recovery codes of a built-in user were removed by user administration.</summary>
    SecondFactorReset = 48,
}
