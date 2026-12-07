using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Thrown when applying migrations (<c>SpoSchemaMode.Migrate</c>, <c>SpoModel.ApplyMigrations</c>) fails (D-68).</summary>
/// <remarks>
/// The message names the stream, version and name of the migration, never SQL text or values (D-32, D-40); the provider's exception, if
/// any, is the <see cref="Exception.InnerException"/>. Experimental (D-64).
/// </remarks>
public sealed class SpoMigrationRunException : Exception
{
    /// <summary>A migration failed and the upgrade was rolled back.</summary>
    public const string MigrationFailedCode = "SPO1056";

    /// <summary>The upgrade lock was not acquired in time.</summary>
    public const string LockNotAcquiredCode = "SPO1057";

    /// <summary>The outcome of the commit is unknown.</summary>
    public const string OutcomeUncertainCode = "SPO1058";

    internal SpoMigrationRunException(SpoMigrationRunKind kind, string? stream = null, long? version = null, string? migration = null, Exception? innerException = null)
        : base(AbstractionsMessages.MigrationRun(kind, stream ?? string.Empty, version ?? 0, migration ?? string.Empty), innerException)
    {
        Kind = kind;
        Code = kind switch
        {
            SpoMigrationRunKind.MigrationFailed => MigrationFailedCode,
            SpoMigrationRunKind.LockNotAcquired => LockNotAcquiredCode,
            _ => OutcomeUncertainCode,
        };
        Stream = stream;
        Version = version;
        Migration = migration;
    }

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }

    /// <summary>Why applying failed.</summary>
    public SpoMigrationRunKind Kind { get; }

    /// <summary>The stream of the failed migration, or null.</summary>
    public string? Stream { get; }

    /// <summary>The version of the failed migration, or null.</summary>
    public long? Version { get; }

    /// <summary>The name of the failed migration, or null.</summary>
    public string? Migration { get; }
}
