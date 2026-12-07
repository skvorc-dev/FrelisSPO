using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A result with a primary constructor.</summary>
[SpoSqlResult]
public partial record RrOpen(string Number, DateOnly Due, int Lines);

/// <summary>A result with settable properties and nullable members.</summary>
[SpoSqlResult]
public partial class RrBag
{
    public string Name { get; set; } = "";

    public int? Count { get; set; }

    public decimal Money { get; set; }

    public Guid Token { get; set; }

    public byte[]? Data { get; set; }

    public DateTime Moment { get; init; }
}

/// <summary>A result type without the attribute.</summary>
public sealed record RrPlain(int A);

/// <summary>
/// Typed results of raw SQL reads (card P1.F21.2, D-136): generated readers by column name, strict matching, scalars, the refusal of entities,
/// and a decimal member that never takes a floating-point value.
/// </summary>
public abstract class RawSqlResultTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<BulkStatementModule>().Build(NewProvider());

    private static SpoObjectSpaceException Result(Action call)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(call);
        Assert.Equal(SpoObjectSpaceException.RawSqlResult, error.Code);
        return error;
    }

    [ConformanceFact]
    public void ARecordIsReadByTheNamesOfItsColumnsWhateverTheCase()
    {
        using var space = Open(Model());
        var due = new DateOnly(2026, 12, 1);

        var items = space.Raw<RrOpen>($"SELECT {"INV-1"} AS Number, {due} AS DUE, {3} AS lines").ToList();
        Assert.Equal([new RrOpen("INV-1", due, 3)], items);
        // Column order does not matter.
        Assert.Equal(new RrOpen("x", due, 1), space.Raw<RrOpen>($"SELECT {1} AS Lines, {due} AS Due, {"x"} AS Number").FirstOrDefault());
    }

    [ConformanceFact]
    public void AClassWithSettablePropertiesTakesEveryMemberTypeAndNullableOnes()
    {
        using var space = Open(Model());
        var key = Guid.CreateVersion7();
        var when = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc);

        var bag = space.Raw<RrBag>(
            $"SELECT {"n"} AS Name, {(int?)null} AS Count, {1.5m} AS Money, {key} AS Token, {(byte[]?)null} AS Data, {when} AS Moment").ToList().Single();
        Assert.Equal(("n", (int?)null, 1.5m, key, (byte[]?)null, when), (bag.Name, bag.Count, bag.Money, bag.Token, bag.Data, bag.Moment));
        var filled = space.Raw<RrBag>($"SELECT {"n"} AS Name, {7} AS Count, {2m} AS Money, {key} AS Token, {new byte[] { 1 }} AS Data, {when} AS Moment").ToList().Single();
        Assert.Equal(7, filled.Count);
        Assert.Equal(new byte[] { 1 }, filled.Data);
    }

    [ConformanceFact]
    public void AMissingColumnAnExtraColumnAndANullInARequiredMemberAreTypedErrorsWithoutValues()
    {
        using var space = Open(Model());
        const string secret = "needle-7c1d";

        var missing = Result(() => space.Raw<RrOpen>($"SELECT {secret} AS Number, {1} AS Lines").ToList());
        Assert.Contains("Due", missing.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secret, missing.Message, StringComparison.Ordinal);
        var extra = Result(() => space.Raw<RrOpen>($"SELECT {secret} AS Number, {new DateOnly(2026, 1, 1)} AS Due, {1} AS Lines, {2} AS Surplus").ToList());
        Assert.Contains("Surplus", extra.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secret, extra.Message, StringComparison.Ordinal);
        var twice = Result(() => space.Raw<RrOpen>($"SELECT {secret} AS Number, {secret} AS NUMBER, {new DateOnly(2026, 1, 1)} AS Due, {1} AS Lines").ToList());
        Assert.DoesNotContain(secret, twice.Message, StringComparison.Ordinal);
        var nothing = Result(() => space.Raw<RrOpen>($"SELECT {(string?)null} AS Number, {new DateOnly(2026, 1, 1)} AS Due, {1} AS Lines").ToList());
        Assert.Contains("Number", nothing.Message, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void ScalarsStayScalarsAndAnEntityOrAnUnmarkedTypeIsRefused()
    {
        using var space = Open(Model());

        Assert.Equal(5, space.Raw<int>($"SELECT {5}").FirstOrDefault());
        Assert.Contains("GetObjectByKey", Result(() => space.Raw<BkItem>($"SELECT {1}")).Message, StringComparison.Ordinal);
        Assert.Contains("RrPlain", Result(() => space.Raw<RrPlain>($"SELECT {1} AS A")).Message, StringComparison.Ordinal);
        Result(() => space.Raw<int>($"SELECT {1} AS A, {2} AS B").ToList());
    }

    [ConformanceFact]
    public void ADecimalMemberReadsAStoredDecimalExactlyAndNeverTakesAFloatingPointValue()
    {
        using var space = Open(Model());
        var key = Guid.CreateVersion7();
        var when = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc);

        Assert.Equal(1.5m, space.Raw<RrBag>($"SELECT {"n"} AS Name, {1} AS Count, {1.5m} AS Money, {key} AS Token, {(byte[]?)null} AS Data, {when} AS Moment").ToList().Single().Money);
        // CAST(… AS FLOAT) is floating point on every provider; the decimal member refuses it and names the member and the type.
        var error = Result(() => space.Raw<RrBag>(
            $"SELECT {"n"} AS Name, {1} AS Count, CAST(1.5 AS FLOAT) AS Money, {key} AS Token, {(byte[]?)null} AS Data, {when} AS Moment").ToList());
        Assert.Contains("Money", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("floating", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public async Task TheAsyncTerminalsReadResultTypesToo()
    {
        using var space = Open(Model());
        var due = new DateOnly(2026, 12, 1);
        var query = space.Raw<RrOpen>($"SELECT {"a"} AS Number, {due} AS Due, {1} AS Lines");

        Assert.Equal(new RrOpen("a", due, 1), (await query.ToListAsync()).ToList().Single());
        Assert.Equal(new RrOpen("a", due, 1), await query.FirstOrDefaultAsync());
    }
}
