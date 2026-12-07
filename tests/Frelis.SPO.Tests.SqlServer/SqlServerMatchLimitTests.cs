using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.SqlServer.Data;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>A text match longer than a SQL Server LIKE pattern takes is refused with SPO1231 before any SQL is built (card P1.F18.5).</summary>
public sealed class SqlServerMatchLimitTests
{
    private static readonly SchemaTable Note = new("Note", [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("Text", SpoStorageType.String, true)], ["Id"]);

    private static SpoQuery Query(SpoPredicate where) => new(Note, where, [], null, null);

    private static SpoStringMatchPredicate Match(int length, SpoStringMatchKind kind = SpoStringMatchKind.Contains) =>
        new("Text", kind, "%" + new string('x', length - 1));

    [Theory]
    [InlineData(SpoStringMatchKind.StartsWith)]
    [InlineData(SpoStringMatchKind.EndsWith)]
    [InlineData(SpoStringMatchKind.Contains)]
    public void ATextOfTheLimitPassesAndOneMoreIsRefusedNamingTheColumnAndTheLimit(SpoStringMatchKind kind)
    {
        var fits = Query(Match(SqlServerMatchLimit.MaxTextLength, kind));
        Assert.Same(fits, SqlServerMatchLimit.Checked(fits));

        var ex = Assert.Throws<SpoValueException>(() => SqlServerMatchLimit.Checked(Query(Match(SqlServerMatchLimit.MaxTextLength + 1, kind))));
        Assert.Equal(SpoValueException.MatchTextTooLongCode, ex.Code);
        Assert.Equal("Note", ex.Table);
        Assert.Equal("Text", ex.Column);
        Assert.Contains("1998", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("xxxx", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMatchIsFoundUnderNotOrAndInAJoinAndInAProbe()
    {
        var other = new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, Guid.Empty);
        var deep = new SpoNotPredicate(new SpoOrPredicate(other, new SpoAndPredicate(other, Match(5000))));
        Assert.Throws<SpoValueException>(() => SqlServerMatchLimit.Checked(Query(deep)));

        var joined = new SpoQuery(Note, other, [], null, null) { Alias = "a", Join = new SpoJoin(Query(Match(5000)) with { Alias = "b" }, "Id", "Id") };
        Assert.Throws<SpoValueException>(() => SqlServerMatchLimit.Checked(joined));

        Assert.Throws<SpoValueException>(() => SqlServerMatchLimit.Checked([(Note, (SpoPredicate)Match(5000))]));
    }

    [Fact]
    public void OtherPredicatesHaveNoLimit()
    {
        var query = Query(new SpoComparisonPredicate("Text", SpoComparisonOperator.Equal, new string('x', 10_000)));
        Assert.Same(query, SqlServerMatchLimit.Checked(query));
    }
}
