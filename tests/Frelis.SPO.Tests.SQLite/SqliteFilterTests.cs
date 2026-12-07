using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The provider rule of a filter on SQLite (card P1.F10.6a, D-67): a decimal compares only in the scaled-integer format.</summary>
public sealed class SqliteFilterTests
{
    private static readonly SpoFilter Amount = SpoFilter.FromLambda<SfTask>(x => x.Amount > 1.5m);

    [Fact]
    public void ADecimalStoredAsTextIsRefusedNamingTheProvider()
    {
        var provider = new SqliteProvider();
        var model = new SpoModelBuilder().AddModule<SpoFilterModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.Text }).Build(provider);
        var info = model.FindEntity(typeof(SfTask))!; // Safe: the module registers SfTask.

        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => FilterRenderer.Render(Amount, info, null, SqliteDialect.Instance, provider.Name));
        Assert.Equal("SPO1013", ex.Code);
        Assert.Equal("Amount (decimal)", ex.Operator);
        Assert.Contains(provider.Name, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("1.5", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADecimalInTheScaledIntegerFormatIsRendered()
    {
        var provider = new SqliteProvider();
        var model = new SpoModelBuilder().AddModule<SpoFilterModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Build(provider);
        var info = model.FindEntity(typeof(SfTask))!; // Safe: the module registers SfTask.

        var predicate = Assert.IsType<SpoComparisonPredicate>(FilterRenderer.Render(Amount, info, null, SqliteDialect.Instance, provider.Name));
        Assert.Equal(SpoComparisonOperator.GreaterThan, predicate.Operator);
        Assert.Equal(1.5m, predicate.Value);
    }
}
