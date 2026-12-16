using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("b090ee0d-a4ba-472a-8068-37eaad2ea967")]
public partial class ProviderRangeRow : SPOLiteObject<Guid>
{
    [SpoField(1)] public long Amount { get => field; set => SetPropertyValue(ref field, value); }
}

public sealed class ProviderRangeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ProviderRangeRow.SpoMetadata];
}

public abstract class ProviderRangeErrorTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool remote = fixture.IsRemote;

    [ConformanceFact]
    public void AWriteThatOverflowsThePhysicalColumnIsRefusedWithoutTheValue()
    {
        const long sentinel = 824795613007L;
        var provider = NewProvider();
        var model = new SpoModelBuilder().AddModule<ProviderRangeModule>().Build(provider);
        using (var seed = Open(model))
        {
            seed.CreateObject<ProviderRangeRow>().Amount = 1;
            seed.CommitChanges();
        }

        // The metadata still says Int64, so it can bind the sentinel. The real database now enforces the narrower range.
        Db.Execute(provider.Name == "PostgreSQL"
            ? "ALTER TABLE \"ProviderRangeRow\" ALTER COLUMN \"Amount\" TYPE integer"
            : "ALTER TABLE \"ProviderRangeRow\" ALTER COLUMN \"Amount\" int NOT NULL");

        using var space = Open(model);
        space.CreateObject<ProviderRangeRow>().Amount = sentinel;
        var error = Assert.Throws<SpoValueException>(space.CommitChanges);
        Assert.Equal("SPO1262", error.Code);
        var text = sentinel.ToString(CultureInfo.InvariantCulture);
        Assert.DoesNotContain(text, error.Message, StringComparison.Ordinal);
        if (remote)
        {
            Assert.Null(error.InnerException);
            Assert.DoesNotContain(text, error.ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.NotNull(error.InnerException);
        }
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"ProviderRangeRow\""), CultureInfo.InvariantCulture));
    }
}
