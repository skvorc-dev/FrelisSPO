using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A lite class with a <c>long</c> key the database generates, alone, so a hand-written table is easy to write.</summary>
[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c01", Table = "DkEntry")]
public partial class DkEntry : SPOLiteObject<long>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>The same table with a key the application assigns: what <see cref="DkEntry"/> was before it got the attribute.</summary>
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c02", Table = "DkEntry")]
public partial class DkAssignedEntry : SPOLiteObject<long>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c03")]
public partial class DkOrder : SPOObject<int>
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoAssociation("DkOrder-Lines")] public partial SpoCollection<DkLine> Lines { get; }
    [SpoAssociation("DkOrder-Tags")] public partial SpoCollection<DkTag> Tags { get; }
}

[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c04")]
public partial class DkLine : SPOLiteObject<long>
{
    [SpoField(1), SpoAssociation("DkOrder-Lines")] public partial DkOrder? Order { get; set; }
}

[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c05")]
public partial class DkTag : SPOLiteObject<int>
{
    [SpoAssociation("DkOrder-Tags")] public partial SpoCollection<DkOrder> Orders { get; }
}

[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c06")]
public partial class DkParty : SPOObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoMapInheritance(SpoInheritance.OwnTable)]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c07")]
public partial class DkPerson : DkParty
{
    [SpoField(2)] public string? Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); }
}

public sealed class DkEntryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkEntry.SpoMetadata];
}

public sealed class DkAssignedEntryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkAssignedEntry.SpoMetadata];
}

public sealed class DkShopModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkOrder.SpoMetadata, DkLine.SpoMetadata, DkTag.SpoMetadata, DkParty.SpoMetadata, DkPerson.SpoMetadata];
}

/// <summary>Keys the database generates (<c>[SpoDatabaseKey]</c>, card P1.F20.1, D-135): the created schema and the forms of an existing database.</summary>
public abstract class DatabaseKeySchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>Statements that create the table <c>DkEntry</c> with a generated key, in each form an existing database may have.</summary>
    protected abstract IReadOnlyList<IReadOnlyList<string>> GeneratedForms { get; }

    /// <summary>Statements that create the table <c>DkEntry</c> with a key the database does not generate.</summary>
    protected abstract IReadOnlyList<IReadOnlyList<string>> NotGeneratedForms { get; }

    /// <summary>The statements that remove the table <c>DkEntry</c> and whatever a form made beside it.</summary>
    protected abstract IReadOnlyList<string> DropEntry { get; }

    private SpoModel Model<TModule>(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) where TModule : ISpoModule, new() =>
        new SpoModelBuilder().AddModule<TModule>().UseSchemaMode(mode).Build(NewProvider());

    private long Number(string sql) => Convert.ToInt64(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture);

    private void Run(IReadOnlyList<string> statements)
    {
        foreach (var statement in statements)
            Db.Execute(statement);
    }

    [ConformanceFact]
    public void OnlyTheKeyOfATableOfAGeneratedRootIsGenerated()
    {
        var schema = Model<DkShopModule>().Schema;

        var generated = schema.Tables.SelectMany(t => t.Columns.Where(c => c.IsGenerated).Select(c => t.Name + "." + c.Name)).Order(StringComparer.Ordinal);

        // Not the reference column, not the link table's columns, not the key a derived class's own table copies from the root.
        Assert.Equal(["DkLine.Id", "DkOrder.Id", "DkParty.Id"], generated);
        Assert.All(new[] { DkOrder.SpoMetadata, DkLine.SpoMetadata, DkParty.SpoMetadata, DkPerson.SpoMetadata },
            m => Assert.Equal(SpoKeyGeneration.Database, m.KeyGeneration));
        Assert.Equal(SpoKeyGeneration.Application, DkTag.SpoMetadata.KeyGeneration);
    }

    [ConformanceFact]
    public void ACreatedDatabaseGeneratesTheKeyNeverReusesItAndPassesBothChecks()
    {
        Open(Model<DkEntryModule>()).Dispose();

        Db.Execute("INSERT INTO \"DkEntry\" (\"Name\") VALUES ('a')");
        Db.Execute("INSERT INTO \"DkEntry\" (\"Name\") VALUES ('b')");
        var second = Number("SELECT max(\"Id\") FROM \"DkEntry\"");
        Db.Execute("DELETE FROM \"DkEntry\" WHERE \"Name\" = 'b'");
        Db.Execute("INSERT INTO \"DkEntry\" (\"Name\") VALUES ('c')");

        Assert.True(Number("SELECT max(\"Id\") FROM \"DkEntry\"") > second);
        Open(Model<DkEntryModule>()).Dispose();
        Open(Model<DkEntryModule>(SpoSchemaMode.CheckOnly)).Dispose();
    }

    [ConformanceFact]
    public void ACreatedDatabaseOfSeveralClassesPassesBothChecks()
    {
        Open(Model<DkShopModule>()).Dispose();

        Open(Model<DkShopModule>()).Dispose();
        Open(Model<DkShopModule>(SpoSchemaMode.CheckOnly)).Dispose();
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsEveryGeneratedFormAndItsRowsAreReadChangedAndDeleted()
    {
        Assert.NotEmpty(GeneratedForms);
        foreach (var form in GeneratedForms)
        {
            Run(form);
            Db.Execute("INSERT INTO \"DkEntry\" (\"Name\") VALUES ('old')");
            var before = Db.SchemaFingerprint();

            using (var space = Open(Model<DkEntryModule>(SpoSchemaMode.CheckOnly)))
            {
                var entry = space.Query<DkEntry>().Single();
                Assert.True(entry.Id > 0);
                entry.Name = "new";
                space.CommitChanges();
                Assert.Equal("new", Db.Scalar("SELECT \"Name\" FROM \"DkEntry\""));
                space.Delete(entry);
                space.CommitChanges();
            }

            Assert.Equal(0L, Number("SELECT count(*) FROM \"DkEntry\""));
            Assert.Equal(before, Db.SchemaFingerprint());
            Run(DropEntry);
        }
    }

    [ConformanceFact]
    public void CheckOnlyReportsAKeyColumnTheDatabaseDoesNotGenerate()
    {
        Assert.NotEmpty(NotGeneratedForms);
        foreach (var form in NotGeneratedForms)
        {
            Run(form);
            var before = Db.SchemaFingerprint();

            var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model<DkEntryModule>(SpoSchemaMode.CheckOnly)).Dispose());

            Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "DkEntry", "Id"), error.Differences);
            Assert.Equal(before, Db.SchemaFingerprint());
            Run(DropEntry);
        }
    }
}
