using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Catalog checks for declared defaults on each provider. Server cases run in the live gate.</summary>
public abstract class DeclaredDefaultCheckTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public void CheckOnlyWarnsAndLeavesTheCatalogUnchanged()
    {
        Db.Execute("""CREATE TABLE "DeclaredDefaultItem" ("Id" INTEGER NOT NULL PRIMARY KEY, "Amount" INTEGER NOT NULL DEFAULT (99))""");
        var before = Db.SchemaFingerprint();
        var trace = new RecordingTrace();
        var check = new SpoModelBuilder().AddModule<DeclaredDefaultModule>().UseTrace(trace)
            .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(Db.CreateProvider());
        Db.OpenObjectSpace(check).Dispose();

        var warning = Assert.Single(trace.Entries, static entry => entry.Id == SpoTraceEvent.ColumnDefaultDiffers);
        Assert.Contains("DeclaredDefaultItem.Amount", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("99", warning.Message, StringComparison.Ordinal);
        Assert.Equal(before, Db.SchemaFingerprint());
    }

    [ConformanceFact]
    public void CreatingTheDeclaredDefaultMatchesTheCatalogAndFillsRawInserts()
    {
        var created = new SpoModelBuilder().AddModule<DeclaredDefaultModule>().Build(NewProvider());
        Open(created).Dispose();
        Db.Execute("""INSERT INTO "DeclaredDefaultItem" ("Id") VALUES (1)""");
        var trace = new RecordingTrace();
        var checking = new SpoModelBuilder().AddModule<DeclaredDefaultModule>().UseTrace(trace)
            .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        using var app = Open(checking);
        var item = app.GetObjectByKey<DeclaredDefaultItem>(1)!;
        var expected = NewProvider().Name switch { "SQLite" => 42, "PostgreSQL" => 43, _ => 44 };
        Assert.Equal(expected, item.Amount);
        Assert.DoesNotContain(trace.Entries, static entry => entry.Id == SpoTraceEvent.ColumnDefaultDiffers);
    }
}
