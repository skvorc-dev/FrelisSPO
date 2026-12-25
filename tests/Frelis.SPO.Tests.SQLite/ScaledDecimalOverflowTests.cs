using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a20")]
public partial class WideAmount : SPOLiteObject<int>
{
    [SpoField(1), SpoPrecision(18, 0)] public decimal Whole { get => field; set => SetPropertyValue(nameof(Whole), ref field, value); }
    [SpoField(2), SpoPrecision(18, 4)] public decimal Fine { get => field; set => SetPropertyValue(nameof(Fine), ref field, value); }
    [SpoField(3), SpoPrecision(18, 4)] public decimal Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }
    [SpoField(4), SpoPrecision(18, 0)] public decimal? Maybe { get => field; set => SetPropertyValue(nameof(Maybe), ref field, value); }
}

public sealed class WideAmountModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WideAmount.SpoMetadata];
}

/// <summary>
/// SQLite computes a decimal stored as a scaled integer in 64 bits. A calculation or a rescaling that leaves them fails as SPO1262 and never
/// continues as an approximate number. PostgreSQL and SQL Server compute such decimals wider and return the value.
/// </summary>
public sealed class ScaledDecimalOverflowTests(SqliteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private const decimal Huge = 999_999_999_999_999_999m;

    // A small row and, unless asked for that one alone, a row whose values leave 64 bits once rescaled or multiplied.
    private SpoModel Model(bool huge = true)
    {
        var model = new SpoModelBuilder().AddModule<WideAmountModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Build(NewProvider());
        using var space = Open(model);
        var small = space.CreateObject<WideAmount>(1);
        (small.Whole, small.Fine, small.Other, small.Maybe) = (2, 1.5m, 1.5m, null);
        if (huge)
        {
            var large = space.CreateObject<WideAmount>(2);
            (large.Whole, large.Fine, large.Other, large.Maybe) = (Huge, 1, 2, Huge);
        }
        space.CommitChanges();
        return model;
    }

    private static void Overflows(Action statement) => Assert.Equal("SPO1262", Assert.Throws<SpoValueException>(statement).Code);

    [Fact]
    public void AFilterFails()
    {
        using var space = Open(Model());
        var rows = space.Query<WideAmount>();
        Overflows(() => rows.Where(x => x.Whole * x.Whole > 0m).ToList());
        Overflows(() => rows.Where(x => x.Whole + 0.0001m > 0m).ToList()); // the column is rescaled beside the constant
        Overflows(() => rows.Where(x => x.Whole > x.Fine + 0m).ToList()); // and here to compare it
        Overflows(() => rows.Where(x => x.Maybe > x.Fine + 0m).ToList());
        Overflows(() => rows.Where(x => x.Maybe + x.Fine > 0m).ToList());
        // Approximate numbers would call these two sums equal although Fine and Other differ.
        Overflows(() => rows.Where(x => x.Id == 2 && x.Whole + x.Fine == x.Whole + x.Other).ToList());
        Overflows(() => rows.Count(x => x.Fine * x.Whole > 0m));
    }

    [Fact]
    public void ASelectionAnOrderAndAGroupKeyFail()
    {
        using var space = Open(Model());
        var rows = space.Query<WideAmount>();
        Overflows(() => rows.Select(x => new { V = x.Whole + x.Fine }).ToList());
        Overflows(() => rows.Select(x => new { V = x.Whole * x.Other }).ToList());
        Overflows(() => rows.OrderByDescending(x => x.Whole + x.Fine).ToList());
        Overflows(() => rows.GroupBy(x => x.Whole + x.Fine).Select(g => new { g.Key }).ToList());
    }

    [Fact]
    public void ABulkStatementChangesNoRow()
    {
        using var space = Open(Model());
        var rows = space.Query<WideAmount>();
        Overflows(() => rows.Where(x => x.Whole * x.Whole < 0m).ExecuteDelete());
        Overflows(() => rows.Where(x => x.Whole + x.Fine > 0m).ExecuteUpdate(s => s.Set(x => x.Other, 7m)));
        Assert.Equal([1.5m, 2m], rows.OrderBy(x => x.Id).Select(x => new { x.Other }).ToList().Select(a => a.Other).ToList());
    }

    [Fact]
    public void ACalculationThatFitsIsExactAndKeepsNull()
    {
        using var space = Open(Model(huge: false));
        var rows = space.Query<WideAmount>();
        Assert.Equal(3.5m, rows.Select(x => new { V = x.Whole + x.Fine }).ToList().Single().V);
        Assert.Equal(3m, rows.Select(x => new { V = x.Whole * x.Other }).ToList().Single().V);
        Assert.Null(rows.Select(x => new { V = x.Maybe + x.Fine }).ToList().Single().V);
        Assert.Equal(1, rows.Count(x => x.Whole > x.Fine + 0m));
        Assert.Equal(1, rows.Count(x => x.Whole + 0.0001m == 2.0001m));
        Assert.Equal(0, rows.Count(x => x.Maybe > x.Fine + 0m));
    }
}
