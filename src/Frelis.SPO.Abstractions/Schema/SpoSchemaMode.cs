namespace Frelis.SPO.Abstractions.Schema;

/// <summary>How an existing database is treated when an ObjectSpace opens (D-50).</summary>
/// <remarks>Both modes reject a mismatch with <see cref="SpoSchemaMismatchException"/> and change nothing.</remarks>
public enum SpoSchemaMode
{
    /// <summary>Creates the schema in an empty database; otherwise the database must match the model exactly.</summary>
    CreateOrCheck,

    /// <summary>Checks the model's tables and columns and runs no DDL. Extra tables are ignored, and extra columns are allowed when nullable or defaulted.</summary>
    CheckOnly,
    /// <summary>
    /// Checks the migration history only and changes nothing: the database must be stamped and every stream at the model's state.
    /// Fails with <see cref="SpoMigrationStateException"/> (SPO1041 not under migrations, SPO1042 pending, SPO1043 newer). It reads no
    /// model table, so it is fast on large models (migrations.md). Experimental until the migration cards land.
    /// </summary>
    RequireCurrent,

    /// <summary>
    /// Creates and stamps an empty database from the model, or applies the pending migrations of a stamped one, all in one transaction under a
    /// lock (PostgreSQL advisory lock, SQLite <c>BEGIN IMMEDIATE</c>), then verifies the structure against the model before it commits (D-68).
    /// A database with tables but no history is refused (SPO1041). Experimental (D-64).
    /// </summary>
    Migrate,
}
