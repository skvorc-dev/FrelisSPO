namespace Frelis.SPO.Abstractions.Schema;

/// <summary>Why <c>RequireCurrent</c> refused a database (migrations.md, schema modes).</summary>
public enum SpoMigrationStateKind
{
    /// <summary>The database has tables but no migration history table (SPO1041).</summary>
    NotUnderMigrations,
    /// <summary>The database is older than the model, or empty (SPO1042).</summary>
    Pending,
    /// <summary>The database is ahead of the application (SPO1043).</summary>
    Newer,
    /// <summary>An applied migration's stored checksum differs from the registered migration: it was edited (SPO1055).</summary>
    ChecksumMismatch,
    /// <summary>The database is below the oldest version the application supports, the stream's squash point (SPO1066).</summary>
    BelowOldestSupported,
}
