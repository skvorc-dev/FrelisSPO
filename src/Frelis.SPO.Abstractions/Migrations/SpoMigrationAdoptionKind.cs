namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Why a database was not adopted.</summary>
public enum SpoMigrationAdoptionKind
{
    /// <summary>The database does not match the baseline snapshot (SPO1059).</summary>
    Mismatch,
    /// <summary>The foreign version is missing, unreadable or not one of the baseline's (SPO1060).</summary>
    UnknownForeignVersion,
}
