using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("2ec1d2b2-00c0-472c-a36f-66a963566d03")]
[SpoIndex(nameof(Text))]
public sealed partial class ScriptNote : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(120)]
    public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class ScriptNoteModule : ISpoModule
{
    internal static readonly AsyncLocal<IReadOnlyList<ISpoUpdateScript>?> Scripts = new();
    internal static readonly AsyncLocal<IReadOnlyList<ISpoSeeder>?> SeederList = new();

    public string Stream => "app";
    public IEnumerable<EntityMetadata> Entities => [ScriptNote.SpoMetadata];
    public IEnumerable<ISpoUpdateScript> UpdateScripts => Scripts.Value ?? [];
    public IEnumerable<ISpoSeeder> Seeders => SeederList.Value ?? [];
}

/// <summary>The model, migrations and comparisons that the migration script suites share.</summary>
internal static class MigrationScripts
{
    internal static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-0000000000c1");
    internal const string StoredNote = "only present in the starting database";
    internal const string ConfiguredNote = "a'); DROP TABLE ScriptNote; --";
    internal const string HistoryQuery = """
        SELECT "stream", "version", "name", "kind", "checksum", "model_hash", "state"
        FROM "spo_migrations" ORDER BY "stream", "version"
        """;
    internal const string UpdateQuery = """
        SELECT "module", "script_id", "description", "phase", "script_order", "application_version", "outcome"
        FROM "spo_update_script" ORDER BY "script_id"
        """;

    internal sealed class Operations(Action<SpoMigrationBuilder> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder builder) => operations(builder);
    }

#pragma warning disable SPO0124 // The conformance fixture supplies already-known constant ids at the creation site.
    internal sealed class ScriptableUpdate(string id, SpoUpdatePhase phase, string? sql, Action<SpoUpdateContext> run)
        : ISpoUpdateScript, ISpoScriptableStep
    {
        public string Id => id;
        public string Description => id;
        public int Order => 1;
        public SpoUpdatePhase Phase => phase;
        public void Run(SpoUpdateContext context) => run(context);
        public string? GetScriptSql(string provider) => sql;
    }
#pragma warning restore SPO0124

    internal sealed class ScriptableSeeder(string sql, Action<SpoUpdateContext> run) : ISpoSeeder, ISpoScriptableStep
    {
        public string Name => "seed";
        public void Run(SpoUpdateContext context) => run(context);
        public string? GetScriptSql(string provider) => sql;
    }

    internal static SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<ScriptNoteModule>().UseApplicationVersion("script-test");

    internal static SpoMigrationRegistration Registration(long version, string name, Action<SpoMigrationBuilder> operations) =>
        new("app", version, name, new Operations(operations), null, false);

    internal static SpoMigrationRegistration First() => Registration(1, "initial", migration =>
        migration.CreateTable("ScriptNote", [new("Id", SpoStorageType.Int32, false), new("Text", SpoStorageType.String, false) { MaxLength = 120 }], ["Id"]));

    internal static void Compare(ProviderDatabase leader, ProviderDatabase follower)
    {
        Assert.Equal(leader.SchemaFingerprint(), follower.SchemaFingerprint());
        Assert.Equal(leader.Rows(HistoryQuery).Select(static row => row.ToArray()), follower.Rows(HistoryQuery).Select(static row => row.ToArray()));
    }
}
