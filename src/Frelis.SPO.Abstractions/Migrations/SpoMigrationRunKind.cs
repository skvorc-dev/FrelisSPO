namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Why applying migrations failed.</summary>
public enum SpoMigrationRunKind
{
    /// <summary>A migration failed; the whole upgrade was rolled back (SPO1056).</summary>
    MigrationFailed,
    /// <summary>The upgrade lock was not acquired in time (SPO1057).</summary>
    LockNotAcquired,
    /// <summary>The connection failed during the commit and the outcome could not be read back (SPO1058).</summary>
    OutcomeUncertain,
}
