using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A provider-free model definition bound to a real database (card P1.F9.1a, D-113): the schema <c>Build</c> gives, and subsets.</summary>
public abstract class ModelDefinitionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    // References and collections, many-to-many links, a sequential number with its counter table, declared indexes and a length.
    private static SpoModelBuilder Builder() => new SpoModelBuilder()
        .AddModule<IncludeModule>().AddModule<ManyToManyModule>().AddModule<SequenceModule>().AddModule<DeclaredIndexModule>();

    [ConformanceFact]
    public void ADefinitionBoundToTheProviderCreatesTheSchemaThatBuildChecks()
    {
        var builder = Builder();
        var definition = builder.Define();
        var bound = definition.Bind(NewProvider());
        using (var space = Open(bound))
        {
            space.CreateObject<IncRegion>().Name = "north";
            space.CommitChanges();
        }

        // A change to the builder after Define does not reach the definition; the model Build gives checks the created schema.
        var built = builder.UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        using (var check = Open(built))
            Assert.Equal("north", Assert.Single(check.Query<IncRegion>().ToList()).Name);

        Assert.Equal(built.ExportSchemaSnapshot(), bound.ExportSchemaSnapshot());
        Assert.Equal(built.Schema.Tables.Select(t => t.Name), bound.Schema.Tables.Select(t => t.Name));
        Assert.Equal(definition, Builder().Define());
    }

    [ConformanceFact]
    public void ASubsetBoundToTheProviderCreatesOnlyItsTables()
    {
        var subset = Builder().Define().Subset<SequenceModule>();

        using (var space = Open(subset.Bind(NewProvider())))
            Assert.Empty(space.Query<SqInvoice>().ToList());

        var tables = Db.TableNames();
        Assert.Contains(tables, t => string.Equals(t, "SqInvoice", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(tables, t => string.Equals(t, "IncRegion", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(tables, t => string.Equals(t, "MmPost", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(tables, t => string.Equals(t, "DxInvoice", StringComparison.OrdinalIgnoreCase));
    }
}
