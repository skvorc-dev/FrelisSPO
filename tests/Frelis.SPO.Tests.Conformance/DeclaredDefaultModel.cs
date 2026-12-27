using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

#pragma warning disable SPO0199 // The expression is fixed test data.
[SpoEntity("ec2997ee-3a93-41e3-bf31-ec20208a1301")]
public sealed partial class DeclaredDefaultItem : SPOLiteObject<int>
{
    [SpoField(1), SpoColumnDefault(Sqlite = "40 + 2", PostgreSql = "43", SqlServer = "44")]
    public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

#pragma warning restore SPO0199

public sealed class DeclaredDefaultModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DeclaredDefaultItem.SpoMetadata];

    /// <summary>Fresh schema, initial migration and replacement of a prior default, rendered offline.</summary>
    public static string RenderGolden(ISpoProvider provider, Func<SchemaTable, string> renderCreate)
    {
        var builder = new SpoModelBuilder().AddModule<DeclaredDefaultModule>();
        var model = builder.Build(provider);
        var definition = builder.Define();
        var initial = SpoMigrationScaffolder.Scaffold(definition, provider, null,
            new SpoMigrationScaffoldOptions { Version = 1, Name = "DeclareInitialDefault" });
        Assert.Empty(initial.Refused);
        Assert.Equal(SpoMigrationOperationKind.CreateTable, Assert.Single(initial.Changes).Operation);

        var previous = JsonNode.Parse(initial.Snapshot)!;
        var field = previous["entities"]![0]!["fields"]!.AsArray().Single(static field => (string)field!["column"]! == "Amount")!;
        var defaults = field["columnDefault"]!;
        defaults["sqlite"] = "41";
        defaults["postgresql"] = "41";
        defaults["sqlserver"] = "41";
        var change = SpoMigrationScaffolder.Scaffold(definition, provider, previous.ToJsonString(),
            new SpoMigrationScaffoldOptions { Version = 2, Name = "ChangeDeclaredDefault" });
        Assert.Empty(change.Refused);
        Assert.Equal(SpoMigrationOperationKind.ChangeColumnDefault, Assert.Single(change.Changes).Operation);
        Assert.Contains("ChangeColumnDefault", change.MigrationCode, StringComparison.Ordinal);

        var unchanged = SpoMigrationScaffolder.Scaffold(definition, provider, initial.Snapshot,
            new SpoMigrationScaffoldOptions { Version = 2, Name = "UnchangedDefault" });
        Assert.Empty(unchanged.Changes);
        Assert.Empty(unchanged.Refused);
        var ddl = renderCreate(model.Schema.Tables.Single()) + ";\n" + initial.Script + change.Script;
        return ddl.TrimEnd('\n');
    }
}
