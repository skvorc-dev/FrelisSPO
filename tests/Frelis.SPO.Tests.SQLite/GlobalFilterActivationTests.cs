using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>A priced item whose global filter compares a decimal, which SQLite stores as text.</summary>
[SpoEntity("4d7e9f1a-2b3c-4d5e-8f60-7a8b9c0d1e11")]
public partial class GaPriced : SPOLiteObject<int>
{
    [SpoField(1)] public decimal Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }

    [SpoGlobalFilter("cheap")]
    public static SpoFilter Cheap { get; } = SpoFilter.FromLambda<GaPriced>(x => x.Price < 10m);
}

public sealed class GaPricedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [GaPriced.SpoMetadata];
}

/// <summary>
/// A global filter the provider cannot render fails at activation (card P1.F10.10), not at the first query: a decimal stored as text on
/// SQLite does not compare exactly (card P1.F10.6b), so the model is refused with SPO1167 and the cause as the inner exception.
/// </summary>
public sealed class GlobalFilterActivationTests
{
    [Fact]
    public void AGlobalFilterSqliteCannotCompareFailsAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<GaPricedModule>().Build(new SqliteProvider()));

        Assert.Equal(SpoModelException.GlobalFilterInvalid, error.Code);
        Assert.Contains("cheap", error.Message, StringComparison.Ordinal);
        Assert.IsType<SpoQueryNotSupportedException>(error.InnerException);
    }
}
