using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>Thrown when the database is not in the state the model expects for a migration mode or status; nothing is changed.</summary>
/// <remarks>The message names tables, streams and versions, never SQL text or values (D-32, D-40).</remarks>
public sealed class SpoMigrationStateException : Exception
{
    /// <summary>The database has tables but no migration history (migrations.md).</summary>
    public const string NotUnderMigrationsCode = "SPO1041";

    /// <summary>The database is older than the model, or empty.</summary>
    public const string PendingCode = "SPO1042";

    /// <summary>The database is ahead of the application.</summary>
    public const string NewerCode = "SPO1043";

    /// <summary>An applied migration was edited: its checksum differs from the stored one. Nothing is changed.</summary>
    public const string ChecksumMismatchCode = "SPO1055";

    /// <summary>
    /// The database is below the oldest version the application supports (the stream's squash point, MG-08). Nothing is changed. The
    /// fix is to install a release that reaches the squash point first.
    /// </summary>
    public const string BelowOldestSupportedCode = "SPO1066";

    // The tables of a guarded feature are in the database and the model has the feature turned off.
    internal const string FeatureOffCode = "SPO1648";

    /// <summary>Creates the exception for one of the states of <see cref="SpoMigrationStateKind"/> except <see cref="SpoMigrationStateKind.BelowOldestSupported"/>.</summary>
    /// <param name="kind">Why the database was refused.</param>
    /// <param name="name">The history table for <see cref="SpoMigrationStateKind.NotUnderMigrations"/>, or the stream; null for an empty database.</param>
    /// <param name="version">The version the row records, for <see cref="SpoMigrationStateKind.Newer"/> and <see cref="SpoMigrationStateKind.ChecksumMismatch"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is <see cref="SpoMigrationStateKind.BelowOldestSupported"/>, which needs the squash point's versions.</exception>
    public SpoMigrationStateException(SpoMigrationStateKind kind, string? name = null, long? version = null)
        : base(AbstractionsMessages.MigrationState(kind, name, version))
    {
        Kind = kind;
        Code = kind switch
        {
            SpoMigrationStateKind.NotUnderMigrations => NotUnderMigrationsCode,
            SpoMigrationStateKind.Newer => NewerCode,
            SpoMigrationStateKind.ChecksumMismatch => ChecksumMismatchCode,
            _ => PendingCode,
        };
        Name = name;
        Version = version;
    }

    // A stream is below its squash point: the database is at `version` and the application supports `oldestSupported` and later (MG-08).
    internal SpoMigrationStateException(string stream, long version, long oldestSupported)
        : base(AbstractionsMessages.MigrationBelowOldestSupported(stream, version, oldestSupported))
    {
        Kind = SpoMigrationStateKind.BelowOldestSupported;
        Code = BelowOldestSupportedCode;
        Name = stream;
        Version = version;
        OldestSupported = oldestSupported;
    }

    // The database holds the tables of a guarded feature that the model has turned off. Kind stays Newer: the database has more than
    // the application uses.
    internal SpoMigrationStateException(SpoGuardedFeature feature, string stream, long version)
        : base(AbstractionsMessages.MigrationFeatureOff(feature, stream))
    {
        Kind = SpoMigrationStateKind.Newer;
        Code = FeatureOffCode;
        Name = stream;
        Version = version;
    }

    /// <summary>The stable error code, such as <see cref="NotUnderMigrationsCode"/>.</summary>
    public string Code { get; }

    /// <summary>Why the database was refused.</summary>
    public SpoMigrationStateKind Kind { get; }

    /// <summary>The history table, the stream, or null for an empty database.</summary>
    public string? Name { get; }

    /// <summary>The version of the row that is ahead (<see cref="SpoMigrationStateKind.Newer"/>), or the database's version for a stream below its squash point.</summary>
    public long? Version { get; }

    /// <summary>The stream's oldest supported version, for <see cref="SpoMigrationStateKind.BelowOldestSupported"/>; otherwise null.</summary>
    public long? OldestSupported { get; }
}
