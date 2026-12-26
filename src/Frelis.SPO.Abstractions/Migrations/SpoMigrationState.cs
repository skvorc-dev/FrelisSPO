namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>The overall migration state of one database, as <c>SpoModel.GetMigrationStatus</c> reports it.</summary>
public enum SpoMigrationState
{
    /// <summary>The database has no tables; <c>Migrate</c> would create and stamp it.</summary>
    Empty,
    /// <summary>The database has tables but no migration history (adoptable only with a baseline).</summary>
    NotUnderMigrations,
    /// <summary>Nothing is pending and the history matches the model.</summary>
    Current,
    /// <summary>Migrations are pending.</summary>
    Pending,
    /// <summary>Nothing is pending but the model differs from the history: the model changed without a migration.</summary>
    ModelAhead,
    /// <summary>The database is ahead of the application (SPO1043).</summary>
    Newer,
    /// <summary>An applied migration was edited (SPO1055).</summary>
    ChecksumMismatch,
    /// <summary>A stream is below its squash point, the oldest version the application supports (SPO1066).</summary>
    BelowOldestSupported,
    /// <summary>
    /// The database has the tables of a feature that the model has turned off: the audit trail, read auditing, personal data protection or
    /// the encryption keys (SPO1648). It is not newer than the application, and <c>Migrate</c> refuses it: turn the feature on again.
    /// </summary>
    FeatureOff,
}
