namespace Frelis.SPO.Abstractions.Updates;

/// <summary>Why an update script or seeder failed or was refused (D-187).</summary>
public enum SpoUpdateErrorKind
{
    /// <summary>A script threw; its transaction was rolled back and nothing was recorded (SPO1360).</summary>
    ScriptFailed = 1,

    /// <summary>A seeder threw; its transaction was rolled back (SPO1361).</summary>
    SeederFailed,

    /// <summary>A module declares an invalid script: an empty or too long id, a duplicate id, or two scripts with one order in a phase (SPO1362).</summary>
    InvalidScript,

    /// <summary>Tenant or company mode with scripts or seeders and no scope source (SPO1363).</summary>
    ScopeSourceMissing,

    /// <summary>The database needs update scripts that have not run, and the schema mode forbids running them (SPO1364).</summary>
    Pending,

    /// <summary>The provider cannot keep a script and its run record in one transaction (SPO1365).</summary>
    ProviderNotSupported,

    /// <summary>The scope source returned a unit that does not fit the model's tenant or company mode (SPO1366).</summary>
    InvalidUnit,
}
