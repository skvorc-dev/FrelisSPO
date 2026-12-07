using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>The run-record table <c>spo_update_script</c> of update scripts (D-187, card P1.F9.7): one row per script and unit that ran or was skipped.</summary>
/// <remarks>
/// <para>This is the one place where the columns are defined: the provider creates the table from <see cref="Table"/> and the runner writes
/// and reads rows in the order of <see cref="Columns"/>. Adding or renaming a column changes only this file (the owner's reference table
/// may change the columns, D-187).</para>
/// <para>Unlike the key table it is owned by the update runner, not by a migration stream: scripts of the first phase run before the
/// migrations and need the table first. It is created on demand in a database that has tables, has the application's table prefix, and is no
/// entity's table. The tenant and the company are ordinary columns (the empty Guid for none), part of the key, so a script runs once for each.</para>
/// </remarks>
internal static class UpdateScriptTable
{
    /// <summary>The table name after the application prefix.</summary>
    public const string Name = "spo_update_script";

    public const string Module = "module";
    public const string ScriptId = "script_id";
    public const string TenantId = "tenant_id";
    public const string CompanyId = "company_id";
    public const string Description = "description";
    public const string Phase = "phase";
    public const string Order = "script_order";
    public const string AppliedAt = "applied_at";
    public const string ApplicationVersion = "application_version";
    public const string DurationMs = "duration_ms";
    public const string Outcome = "outcome";

    /// <summary>The longest module (stream) id; the key must stay under the smallest index limit of the providers.</summary>
    public const int ModuleLength = 200;

    /// <summary>The longest script id.</summary>
    public const int ScriptIdLength = 100;

    /// <summary>The longest description; a longer one is cut when the record is written.</summary>
    public const int DescriptionLength = 500;

    /// <summary>The longest application version.</summary>
    public const int VersionLength = 100;

    /// <summary>The script ran and its record was written in its transaction.</summary>
    public const int Applied = 1;

    /// <summary>The script did not run: the database was new, built from the current model, so the data fix has nothing to fix.</summary>
    public const int SkippedNewDatabase = 2;

    /// <summary>Phase value stored for a seeder stamp row in <c>spo_update_script</c> (scripts use 1 = BeforeSchema, 2 = AfterSchema).</summary>
    public const int SeederPhase = 3;

    /// <summary>Builds the <c>script_id</c> value for a seeder stamp: <c>seeder:&lt;name&gt;@&lt;version&gt;</c>.</summary>
    public static string SeederStampId(string name, int version) => $"seeder:{name}@{version}";

    /// <summary>The column names in table order; the row values follow it.</summary>
    public static readonly IReadOnlyList<string> Columns =
        [Module, ScriptId, TenantId, CompanyId, Description, Phase, Order, AppliedAt, ApplicationVersion, DurationMs, Outcome];

    /// <summary>The table as the schema model has it, with the application prefix.</summary>
    public static SchemaTable Table(string? tablePrefix, SpoStorageFormats formats) => new((tablePrefix ?? string.Empty) + Name,
    [
        new SchemaColumn(Module, SpoStorageType.String, false) { MaxLength = ModuleLength },
        new SchemaColumn(ScriptId, SpoStorageType.String, false) { MaxLength = ScriptIdLength },
        new SchemaColumn(TenantId, SpoStorageType.Guid, false, formats.Guid),
        new SchemaColumn(CompanyId, SpoStorageType.Guid, false, formats.Guid),
        new SchemaColumn(Description, SpoStorageType.String, false) { MaxLength = DescriptionLength },
        new SchemaColumn(Phase, SpoStorageType.Int32, false),
        new SchemaColumn(Order, SpoStorageType.Int32, false),
        new SchemaColumn(AppliedAt, SpoStorageType.DateTime, false, DateTimeFormat: formats.DateTime),
        new SchemaColumn(ApplicationVersion, SpoStorageType.String, false) { MaxLength = VersionLength },
        new SchemaColumn(DurationMs, SpoStorageType.Int64, false),
        new SchemaColumn(Outcome, SpoStorageType.Int32, false),
    ], [Module, ScriptId, TenantId, CompanyId]);
}
