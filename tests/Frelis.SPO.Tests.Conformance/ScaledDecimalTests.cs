using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("a6f1d3c2-8e47-4b59-9c1d-3b7e5a2f4d80")]
public partial class PricedLine : SPOBaseObject
{
    [SpoField(1)][SpoPrecision(18, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2)][SpoPrecision(10, 4)] public decimal? Rate { get => field; set => SetPropertyValue(nameof(Rate), ref field, value); }
    [SpoField(3)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

public sealed class PricedLineModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PricedLine.SpoMetadata];
}

// A decimal that declares no size. It has an entity of its own: SQL Server refuses such a model (SPO1103), so the entities most
// suites share declare a size, and only the tests about an undeclared one use this class.
[SpoEntity("08796abf-c6e1-43e6-86a5-7dd3609d4fd0")]
public partial class FreeAmount : SPOBaseObject
{
    [SpoField(1)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

public sealed class FreeAmountModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FreeAmount.SpoMetadata];
}

/// <summary>Queryable decimal with a declared size, stored as a scaled integer on SQLite and as numeric(p,s) on PostgreSQL (D-67).</summary>
public abstract class ScaledDecimalTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly SpoStorageFormats Scaled = new() { Decimal = SpoDecimalFormat.ScaledInteger };

    private ISpoObjectSpace Open(SpoStorageFormats? formats = null, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<PricedLineModule>().UseStorageFormats(formats ?? Scaled).UseSchemaMode(mode)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private static PricedLine NewLine(ISpoObjectSpace space, decimal amount, decimal? rate = null, string note = "")
    {
        var created = space.CreateObject<PricedLine>();
        created.Amount = amount;
        created.Rate = rate;
        created.Note = note;
        return created;
    }

    private static List<PricedLine> Seed(ISpoObjectSpace space) =>
    [
        NewLine(space, 9.90m, 0.0725m, "a"),
        NewLine(space, 1.10m, null, "b"),
        NewLine(space, -14m, 1.5m, "c"),
        NewLine(space, 3m, null, "d"),
        NewLine(space, 0m, 0.0001m, "e"),
        NewLine(space, 9_999_999_999_999_999.99m, 999_999.9999m, "f"),
        NewLine(space, -9_999_999_999_999_999.99m, -999_999.9999m, "g"),
        NewLine(space, 9.90m, 2m, "h"),
    ];

    // Creates the lines in an ObjectSpace of its own, commits and returns them; the caller reads them as plain data afterwards.
    private List<PricedLine> Save(Func<ISpoObjectSpace, IEnumerable<PricedLine>> lines)
    {
        using var space = Open();
        List<PricedLine> created = [.. lines(space)];
        space.CommitChanges();
        return created;
    }

    [ConformanceFact]
    public void ValuesReadBackWithTheDeclaredScale()
    {
        var invoice = Save(s => [NewLine(s, 1.5m, 2m, "x")])[0];

        using var check = Open();
        var back = check.GetObjectByKey<PricedLine>(invoice.Id)!;
        Assert.Equal(1.5m, back.Amount);
        Assert.Equal("1.50", back.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("2.0000", back.Rate!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void BoundariesNegativesZeroAndNullRoundTrip()
    {
        var seeded = Save(Seed);

        using var check = Open();
        foreach (var invoice in seeded)
        {
            var back = check.GetObjectByKey<PricedLine>(invoice.Id)!;
            Assert.Equal(invoice.Amount, back.Amount);
            Assert.Equal(invoice.Rate, back.Rate);
        }
    }

    [ConformanceFact]
    public void WhereAndOrderByMatchLinqToObjects()
    {
        var seeded = Save(Seed);

        using var check = Open();
        var limit = 3m;
        Assert.Equal(seeded.Where(x => x.Amount > limit).OrderBy(x => x.Amount).ThenBy(x => x.Note).Select(x => x.Note),
            check.Query<PricedLine>().Where(x => x.Amount > limit).OrderBy(x => x.Amount).ThenBy(x => x.Note).ToList().Select(x => x.Note));
        Assert.Equal(seeded.Where(x => x.Amount <= limit).OrderByDescending(x => x.Amount).ThenBy(x => x.Note).Select(x => x.Note),
            check.Query<PricedLine>().Where(x => x.Amount <= limit).OrderByDescending(x => x.Amount).ThenBy(x => x.Note).ToList().Select(x => x.Note));
        Assert.Equal(seeded.Where(x => x.Amount == 9.9m).OrderBy(x => x.Note).Select(x => x.Note),
            check.Query<PricedLine>().Where(x => x.Amount == 9.9m).OrderBy(x => x.Note).ToList().Select(x => x.Note));
        Assert.Equal(seeded.Where(x => x.Amount != 9.9m).OrderBy(x => x.Note).Select(x => x.Note),
            check.Query<PricedLine>().Where(x => x.Amount != 9.9m).OrderBy(x => x.Note).ToList().Select(x => x.Note));
        Assert.Equal(seeded.Where(x => x.Rate == null).OrderBy(x => x.Note).Select(x => x.Note),
            check.Query<PricedLine>().Where(x => x.Rate == null).OrderBy(x => x.Note).ToList().Select(x => x.Note));
        Assert.Equal(seeded.Where(x => x.Rate != null && x.Rate >= 1m).OrderBy(x => x.Rate).Select(x => x.Note),
            check.Query<PricedLine>().Where(x => x.Rate != null && x.Rate >= 1m).OrderBy(x => x.Rate).ToList().Select(x => x.Note));
        // Equal in value although written with another scale (9.90 is stored, 9.9 and 9.900 are asked for).
        Assert.Equal(seeded.Count(x => x.Amount == 9.900m), check.Query<PricedLine>().Count(x => x.Amount == 9.900m));
    }

    [ConformanceFact]
    public void MinMaxSumAndAverageMatchLinqToObjects()
    {
        var seeded = Save(Seed);

        using var check = Open();
        Assert.Equal(seeded.Min(x => x.Amount), check.Query<PricedLine>().Min(x => x.Amount));
        Assert.Equal(seeded.Max(x => x.Amount), check.Query<PricedLine>().Max(x => x.Amount));
        Assert.Equal(seeded.Sum(x => x.Amount), check.Query<PricedLine>().Sum(x => x.Amount));
        Assert.Equal(seeded.Average(x => x.Amount), check.Query<PricedLine>().Average(x => x.Amount));
        Assert.Equal(seeded.Min(x => x.Rate), check.Query<PricedLine>().Min(x => x.Rate));
        Assert.Equal(seeded.Max(x => x.Rate), check.Query<PricedLine>().Max(x => x.Rate));
        Assert.Equal(seeded.Sum(x => x.Rate), check.Query<PricedLine>().Sum(x => x.Rate));
        Assert.Equal(seeded.Average(x => x.Rate), check.Query<PricedLine>().Average(x => x.Rate));
        Assert.Equal(seeded.Where(x => x.Amount > 0).Sum(x => x.Amount), check.Query<PricedLine>().Where(x => x.Amount > 0).Sum(x => x.Amount));
    }

    [ConformanceFact]
    public void AnAverageIsExactDecimalAndNeverFloatingPoint()
    {
        // 0.10 + 0.20 + 0.30 over three rows is exactly 0.2; a floating-point AVG could not promise that.
        Save(s => [NewLine(s, 0.10m), NewLine(s, 0.20m), NewLine(s, 0.30m)]);

        using var check = Open();
        Assert.Equal(0.2m, check.Query<PricedLine>().Average(x => x.Amount));
        Assert.Equal(0.6m, check.Query<PricedLine>().Sum(x => x.Amount));
        Assert.Equal(1m / 3m, new[] { 1m, 0m, 0m }.Average());
        Save(s => [NewLine(s, 1m), NewLine(s, 0m), NewLine(s, 0m)]);
        Assert.Equal((0.6m + 1m) / 6m, check.Query<PricedLine>().Average(x => x.Amount));
    }

    [ConformanceFact]
    public void AggregatesOverNoRowsFollowLinq()
    {
        using var space = Open();
        Assert.Equal(0m, space.Query<PricedLine>().Sum(x => x.Amount));
        Assert.Throws<InvalidOperationException>(() => space.Query<PricedLine>().Average(x => x.Amount));
        Assert.Throws<InvalidOperationException>(() => space.Query<PricedLine>().Min(x => x.Amount));
        Assert.Null(space.Query<PricedLine>().Average(x => x.Rate));
        Assert.Null(space.Query<PricedLine>().Max(x => x.Rate));
        Assert.Equal(0m, space.Query<PricedLine>().Sum(x => x.Rate));
    }

    // Nine of the largest values of (18, 2) still sum inside SQLite's 64-bit scaled integer; twelve do not.
    private const decimal Largest = 9_999_999_999_999_999.99m;

    private void SaveLargest(int rows) => Save(s => [.. Enumerable.Range(0, rows).Select(_ => NewLine(s, Largest, note: "x"))]);

    private readonly bool remote = fixture.IsRemote;

    // The ways a sum of the column is asked for (card P1.F5e.9): each one runs the SUM in the database. A remote ObjectSpace has no GroupBy and no totals.
    private (string Name, Func<decimal> Run)[] Sums(ISpoObjectSpace space)
    {
        (string, Func<decimal>)[] plain =
        [
            ("Sum", () => space.Query<PricedLine>().Sum(x => x.Amount)),
            ("Average", () => space.Query<PricedLine>().Average(x => x.Amount)),
        ];
        if (remote)
            return plain;
        return
        [
            .. plain,
            ("GroupBy Sum", () => space.Query<PricedLine>().GroupBy(x => x.Note).Select(g => g.Sum(x => x.Amount)).ToList().Single()),
            ("GroupBy Average", () => space.Query<PricedLine>().GroupBy(x => x.Note).Select(g => g.Average(x => x.Amount)).ToList().Single()),
            ("page totals", () => space.Query<PricedLine>().OrderBy(x => x.Note).ToPage(1, 5, t => new { Total = t.Sum(x => x.Amount) }).Totals.Total),
        ];
    }

    [ConformanceFact]
    public void ASumJustInsideTheScaledRangeIsExactToTheLastCent()
    {
        SaveLargest(9);

        using var check = Open();
        // A double holds neither the sum nor its cents.
        Assert.All(Sums(check), sum => Assert.Equal(sum.Name.Contains("Average", StringComparison.Ordinal) ? Largest : 89_999_999_999_999_999.91m, sum.Run()));
    }

    [ConformanceFact]
    public void ASumPastTheScaledRangeOfSqliteIsAnOverflowAndNeverAWrongNumber()
    {
        SaveLargest(12);

        using var check = Open();
        foreach (var (name, run) in Sums(check))
        {
            var expected = name.Contains("Average", StringComparison.Ordinal) ? Largest : 119_999_999_999_999_999.88m;
            // SQLite sums the scaled integers in 64 bits, so also an average that would fit overflows with its sum. PostgreSQL and SQL Server sum wider.
            if (NewProvider().Name == "SQLite")
                Assert.True(Record.Exception(() => run()) is OverflowException, name);
            else
                Assert.Equal(expected, run());
        }
        Assert.Equal(Largest, check.Query<PricedLine>().Max(x => x.Amount)); // the ObjectSpace goes on working
    }

    [ConformanceFact]
    public async Task AsyncAggregatesAgree()
    {
        var seeded = Save(Seed);

        using var check = Open();
        Assert.Equal(seeded.Sum(x => x.Amount), await check.Query<PricedLine>().SumAsync(x => x.Amount, CancellationToken.None));
        Assert.Equal(seeded.Average(x => x.Amount), await check.Query<PricedLine>().AverageAsync(x => x.Amount, CancellationToken.None));
    }

    [ConformanceTheory]
    [InlineData("1.001")]
    [InlineData("0.005")]
    [InlineData("-0.001")]
    [InlineData("10000000000000000")]
    [InlineData("-10000000000000000.00")]
    public void AValueThatDoesNotFitTheDeclaredSizeIsRejectedWithSpo1039AndNothingIsWritten(string text)
    {
        var amount = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        using (var space = Open())
        {
            NewLine(space, amount, note: "bad");
            var failure = ThrowsValueError(() => space.CommitChanges());
            Assert.Equal("SPO1039", failure.Code);
            Assert.Equal("Amount", failure.Column);
            Assert.Equal("PricedLine", failure.Table);
        }

        using var check = Open();
        Assert.Empty(check.Query<PricedLine>().ToList());
    }

    [ConformanceFact]
    public void ARateWithTooManyFractionDigitsIsRejectedToo()
    {
        using var space = Open();
        NewLine(space, 1m, 0.00001m);
        var failure = ThrowsValueError(() => space.CommitChanges());
        Assert.Equal("SPO1039", failure.Code);
        Assert.Equal("Rate", failure.Column);
    }

    [ConformanceFact]
    public void TrailingZerosBeyondTheScaleAreExactAndAccepted()
    {
        var invoice = Save(s => [NewLine(s, 1.500m)])[0];

        using var check = Open();
        Assert.Equal("1.50", check.GetObjectByKey<PricedLine>(invoice.Id)!.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ARejectedUpdateLeavesTheStoredRowAndTheTrackingAsTheyWere()
    {
        var invoice = Save(s => [NewLine(s, 5m, note: "kept")])[0];

        using (var space = Open())
        {
            var tracked = space.GetObjectByKey<PricedLine>(invoice.Id)!;
            tracked.Amount = 1.234m;
            Assert.Equal("SPO1039", ThrowsValueError(() => space.CommitChanges()).Code);
            Assert.Equal(1.234m, tracked.Amount);
        }

        using var check = Open();
        Assert.Equal(5m, check.GetObjectByKey<PricedLine>(invoice.Id)!.Amount);
    }

    [ConformanceTheory]
    [InlineData("1.001")]
    [InlineData("100000000000000000")]
    public void AQueryConstantThatDoesNotFitIsRefusedWithSpo1013(string text)
    {
        var constant = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        using var space = Open();
        var failure = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<PricedLine>().Where(x => x.Amount > constant).ToList());
        Assert.Equal("SPO1013", failure.Code);
    }

    [ConformanceFact]
    public void HostileTextNextToDecimalFiltersStaysDataAndTheTableSurvives()
    {
        var hostile = "x'; DROP TABLE \"PricedLine\"; -- \" OR 1=1 /*";
        Save(s => [NewLine(s, 1m, note: hostile), NewLine(s, 2m, note: "other")]);

        using var check = Open();
        var found = check.Query<PricedLine>().Where(x => x.Amount >= 1m && x.Note == hostile).OrderBy(x => x.Amount).ToList();
        Assert.Single(found);
        Assert.Equal(hostile, found[0].Note);
        Assert.Equal(2, check.Query<PricedLine>().Count());
        Assert.Equal(3m, check.Query<PricedLine>().Sum(x => x.Amount));
    }

    [ConformanceFact]
    public void ReopeningInCheckOnlyModeAcceptsTheSchemaItCreated()
    {
        Save(s => [NewLine(s, 1m)]);

        using var check = Open(mode: SpoSchemaMode.CheckOnly);
        Assert.Single(check.Query<PricedLine>().ToList());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScaledIntegerWithoutAUsableDeclaredSizeFailsAtActivationWithSpo1040(bool tooLarge)
    {
        var builder = tooLarge
            ? new SpoModelBuilder().AddModule<WidePricedLineModule>()
            : new SpoModelBuilder().AddModule<FreeAmountModule>(); // FreeAmount.Amount declares no size
        var failure = Assert.Throws<SpoModelException>(() => builder.UseStorageFormats(Scaled).Build(NewProvider()));
        Assert.Equal("SPO1040", failure.Code);
    }

    [ConformanceFact]
    public void TextFormatWithADeclaredSizeStillChecksTheSizeAndKeepsTheScale()
    {
        PricedLine invoice;
        using (var space = Open(new SpoStorageFormats()))
        {
            invoice = NewLine(space, 1.5m, note: "t");
            space.CommitChanges();
            NewLine(space, 1.234m);
            Assert.Equal("SPO1039", ThrowsValueError(() => space.CommitChanges()).Code);
        }

        using var check = Open(new SpoStorageFormats());
        Assert.Equal("1.50", check.GetObjectByKey<PricedLine>(invoice.Id)!.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

[SpoEntity("5b9e2c71-3a84-4d06-8f1b-7c2d9e4a6b13")]
public partial class WidePricedLine : SPOBaseObject
{
    [SpoField(1)][SpoPrecision(19, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

public sealed class WidePricedLineModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WidePricedLine.SpoMetadata];
}
