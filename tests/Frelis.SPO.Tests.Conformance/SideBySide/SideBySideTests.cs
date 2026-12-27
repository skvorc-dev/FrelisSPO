using System.Data.Common;
using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.SideBySide;

[SpoDatabaseKey, SpoLegacyColumns(SoftDeleteMarker = "legacy_deleted", LockCounter = "legacy_revision")]
[SpoLegacyTypeColumn("Kind", TypeTable = "SbType", IdColumn = "Id", NameColumn = "Name")]
[SpoEntity("38c12e27-b6ac-4989-a7fc-0cf57f721b01")]
public partial class SbItem : SPOObject<int>
{
    [SpoField(1)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
    [SpoField(2)] public long Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public bool Enabled { get => field; set => SetPropertyValue(nameof(Enabled), ref field, value); }
    [SpoField(4)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoField(5)] public Guid Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); }
    [SpoField(6)] public DateTime Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
    [SpoField(7), SpoPrecision(12, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(8)] public decimal Exact { get => field; set => SetPropertyValue(nameof(Exact), ref field, value); }

    internal LegacyValues Values
    {
        get => new(Count, Total, Enabled, Label, Token, Stamp, Amount, Exact);
        set => (Count, Total, Enabled, Label, Token, Stamp, Amount, Exact) =
            (value.Count, value.Total, value.Enabled, value.Label, value.Token, value.Stamp, value.Amount, value.Exact);
    }
}

[SpoEntity("38c12e27-b6ac-4989-a7fc-0cf57f721b02"), SpoTypeName("Legacy.Special")]
[SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class SbSpecial : SbItem;

[SpoDatabaseKey, SpoLegacyColumns(SoftDeleteMarker = "legacy_deleted", LockCounter = "legacy_revision")]
[SpoEntity("38c12e27-b6ac-4989-a7fc-0cf57f721b03")]
public sealed partial class SbLink : SPOObject<int>
{
    [SpoField(1), SpoAssociation("SbLink-Source")] public partial SbItem Source { get; set; }
    [SpoField(2), SpoAssociation("SbLink-Target")] public partial SbItem Target { get; set; }
}

public sealed class SbModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SbItem.SpoMetadata, SbSpecial.SpoMetadata, SbLink.SpoMetadata];
}

/// <summary>Two applications using the same preexisting schema, each with its own connection and write rules (P1.F20.8b).</summary>
public abstract class SideBySideTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly ProviderFixture providers = fixture;
    private static readonly string[] AuditColumns = ["CreatedAt", "CreatedBy", "ModifiedAt", "ModifiedBy"];

    protected abstract bool IsSqlite { get; }
    protected abstract DbConnection OpenLegacyConnection(ProviderDatabase database);

    [ConformanceTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BothWritersKeepTheirRowsAndConcurrencyRules(int variant)
    {
        var shape = LegacySchema.For(IsSqlite, variant);
        using var old = new LegacyClient(OpenLegacyConnection(Db), shape);
        shape.Create(old);
        var oldType = old.AddType("Legacy.Special");
        var rootType = old.AddType(typeof(SbItem).FullName!);
        var oldValue = new LegacyValues(-124, -14521, true, "old's payload", Guid.Parse("010ceabb-abcd-4123-a88a-0123456789ab"),
            new DateTime(2026, 8, 24, 12, 43, 8, DateTimeKind.Utc).AddTicks(1234560), -12.34m, 12.345678m);
        var oldId = old.Insert(oldValue, oldType);

        var trace = new RecordingTrace();
        var builder = new SpoModelBuilder().AddModule<SbModule>().UseStorageFormats(shape.Formats)
            .UseSchemaMode(SpoSchemaMode.CheckOnly).UseTrace(trace);
        var model = builder.Build(NewProvider());
        ApplyAuditMigration(builder, model, old);
        var afterMigrationId = old.Insert(oldValue, oldType);
        var before = Db.SchemaFingerprint();

        var newValue = new LegacyValues(123, 12513, false, "new's payload", Guid.Parse("218dc412-e7f3-4981-a576-a8dd71304291"),
            oldValue.Stamp.AddHours(1), 81.29m, -100.123456m);
        int newId;
        using (var app = Open(model))
        {
            var known = Assert.IsType<SbSpecial>(app.GetObjectByKey<SbItem>(oldId));
            Assert.Equal(oldValue, known.Values);
            Assert.Equal(DateTimeKind.Utc, known.Stamp.Kind);
            Assert.Equal(0L, known.Version);
            Assert.Equal(default, known.CreatedAt);
            Assert.Null(known.ModifiedBy);
            Assert.Equal(default, app.GetObjectByKey<SbItem>(afterMigrationId)!.CreatedAt);

            var created = app.CreateObject<SbItem>();
            created.Values = newValue;
            Assert.Equal(0, created.Id);
            app.CommitChanges();
            newId = created.Id;
            Assert.True(newId > afterMigrationId);
            Assert.Equal(newValue, old.Read(newId)!.Values);
            Assert.True(rootType > oldType);
            Assert.Equal(rootType, old.FindType(typeof(SbItem).FullName!));
            Assert.Equal(rootType, old.Read(newId)!.Kind);

            // The old application moves the NULL counter to one. The stale ObjectSpace must refuse the save.
            Assert.True(old.Update(oldId, 0, "old's update"));
            known.Label = "stale ObjectSpace";
            Assert.Throws<SpoConcurrencyException>(app.CommitChanges);
        }

        using (var app = Open(model))
        {
            var known = Assert.IsType<SbSpecial>(app.GetObjectByKey<SbItem>(oldId));
            Assert.Equal("old's update", known.Label);
            Assert.Equal(1L, known.Version);
            Assert.Equal(default, known.ModifiedAt);
            known.Label = "new's update";
            app.CommitChanges();
            var current = old.Read(oldId)!;
            Assert.Equal((oldValue with { Label = "new's update" }, 2, oldType), (current.Values, current.Version, current.Kind!.Value));
            Assert.False(old.Update(oldId, 1, "stale legacy client"));
            Assert.Equal("new's update", old.Read(oldId)!.Values.Label);
        }

        Assert.True(old.Delete(oldId, 2));
        using (var app = Open(model))
        {
            Assert.Null(app.GetObjectByKey<SbItem>(oldId));
            var deleted = Assert.Single(app.Query<SbSpecial>().OnlyDeleted());
            Assert.Equal((oldId, 3L), (deleted.Id, deleted.Version));
            app.Restore(deleted);
            app.CommitChanges();
            Assert.Equal(4, old.Read(oldId)!.Version);

            var newRow = app.GetObjectByKey<SbItem>(newId)!;
            app.Delete(newRow);
            app.CommitChanges();
            Assert.Null(old.Read(newId));
            Assert.True(old.Restore(newId, checked((int)newRow.Version)));
        }

        var oldLink = old.Link(oldId, newId);
        using (var app = Open(model))
        {
            var restored = app.GetObjectByKey<SbItem>(newId)!;
            Assert.Equal(newValue, restored.Values);
            var linked = app.GetObjectByKey<SbLink>(oldLink)!;
            Assert.Equal((oldId, newId), (linked.Source.Id, linked.Target.Id));

            var reversed = app.CreateObject<SbLink>();
            reversed.Source = restored;
            reversed.Target = linked.Source;
            app.CommitChanges();
            Assert.True(reversed.Id > oldLink);
            Assert.Equal((newId, oldId), old.ReadLink(reversed.Id));
            app.Delete(linked);
            app.CommitChanges();
            Assert.Null(old.ReadLink(oldLink));
            app.Restore(Assert.Single(app.Query<SbLink>().OnlyDeleted()));
            app.CommitChanges();
            Assert.Equal((oldId, newId), old.ReadLink(oldLink));
        }

        Assert.Equal(before, Db.SchemaFingerprint());
        var commands = trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!).ToArray();
        Assert.Contains(commands, static c => c.Operation == SpoTraceOperation.Insert);
        Assert.Contains(commands, static c => c.Operation == SpoTraceOperation.Update);
        Assert.DoesNotContain(commands, static c => c.Operation == SpoTraceOperation.Schema
            || c.Sql.TrimStart().StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase)
            || c.Sql.TrimStart().StartsWith("ALTER ", StringComparison.OrdinalIgnoreCase)
            || c.Sql.TrimStart().StartsWith("DROP ", StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public void TheLegacyCatalogCoversEachAcceptedColumnForm()
    {
        var catalogTypes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (var layout = 0; layout < 3; layout++)
        {
            using var database = providers.CreateDatabase();
            var shape = LegacySchema.For(IsSqlite, layout);
            using var old = new LegacyClient(OpenLegacyConnection(database), shape);
            shape.Create(old);
            foreach (var (column, type) in shape.PayloadCatalog(old))
            {
                if (!catalogTypes.TryGetValue(column, out var types))
                    catalogTypes.Add(column, types = new(StringComparer.Ordinal));
                types.Add(type);
            }
        }

        if (IsSqlite)
        {
            Expect("Count", "INTEGER");
            Expect("Total", "INTEGER");
            Expect("Enabled", "INTEGER");
            Expect("Label", "TEXT");
            Expect("Token", "BLOB", "TEXT");
            Expect("Stamp", "INTEGER", "TEXT");
            Expect("Amount", "INTEGER", "TEXT");
            Expect("Exact", "TEXT");
        }
        else
        {
            Expect("Count", "bigint", "integer", "smallint");
            Expect("Total", "bigint", "integer", "smallint");
            Expect("Enabled", "boolean", "integer", "smallint");
            Expect("Label", "character(24)", "character varying(24)", "text");
            Expect("Token", "character(36)", "text", "uuid");
            Expect("Stamp", "timestamp with time zone", "timestamp without time zone");
            Expect("Amount", "numeric(12,2)", "numeric(18,6)", "numeric(20,4)");
            Expect("Exact", "numeric");
        }

        // Both sides in ordinal order, so the expectation does not depend on how it is written.
        void Expect(string column, params string[] forms) =>
            Assert.Equal(forms.Order(StringComparer.Ordinal), catalogTypes[column].Order(StringComparer.Ordinal));
    }

    private void ApplyAuditMigration(SpoModelBuilder builder, SpoModel model, LegacyClient old)
    {
        // The generated keys already exist in the baseline. This migration adds only the nullable audit fields.
        var snapshot = JsonNode.Parse(model.ExportSchemaSnapshot())!;
        foreach (var entity in snapshot["entities"]!.AsArray())
        {
            var fields = entity!["fields"]!.AsArray();
            foreach (var field in fields.Where(static f => AuditColumns.Contains((string)f!["column"]!)).ToArray())
                fields.Remove(field);
        }

        var migration = SpoMigrationScaffolder.Scaffold(builder.Define(),
            NewProvider(), snapshot.ToJsonString(), new SpoMigrationScaffoldOptions { Version = 2, Name = "LegacyAudit" });
        Assert.Empty(migration.Refused);
        Assert.All(migration.Changes, static change =>
        {
            Assert.Equal(SpoMigrationOperationKind.AddColumn, change.Operation);
            Assert.False(change.LosesData);
        });
        Assert.Equal(
            from table in new[] { "SbItem", "SbLink" }
            from name in AuditColumns
            select (table, name),
            migration.Changes.OrderBy(static c => c.Table, StringComparer.Ordinal).ThenBy(static c => c.Name, StringComparer.Ordinal)
                .Select(static c => (c.Table, c.Name!)));
        old.Execute(migration.Script);
    }
}
