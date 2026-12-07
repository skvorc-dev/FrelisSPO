using System.Text.RegularExpressions;
using Frelis.SPO.Benchmarks;
using Frelis.SPO.Core.Query;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Frelis.SPO.Tests.Benchmarks;

/// <summary>
/// Every side of the line-of-business scenarios reads the columns FrankenSPO reads. What FrankenSPO reads is taken from the statement it renders;
/// EF Core's from its statement; Dapper and the hand-written baseline select the lists of LobSql.
/// </summary>
public sealed partial class LineOfBusinessColumnTests
{
    [Theory]
    [InlineData(LobMode.Plain)]
    [InlineData(LobMode.Company)]
    [InlineData(LobMode.Secured)]
    public void EverySideReadsTheColumnsFrankenSpoReads(LobMode mode)
    {
        using var environment = new LobEnvironment(mode, LobProvider.Sqlite);
        using var space = environment.Open();
        var (items, owners, children) = mode switch
        {
            LobMode.Plain => (space.Query<BenchmarkItem>().ToSqlString(), space.Query<PlainOwner>().ToSqlString(), space.Query<PlainChild>().ToSqlString()),
            LobMode.Company => (space.Query<CompanyItem>().ToSqlString(), space.Query<CompanyOwner>().ToSqlString(), space.Query<CompanyChild>().ToSqlString()),
            _ => (space.Query<SecuredItem>().ToSqlString(), space.Query<SecuredOwner>().ToSqlString(), space.Query<SecuredChild>().ToSqlString()),
        };
        using var ef = new LobEf(environment.SqliteConnectionString!, mode).Context();
        var sql = LobSql.For(mode);

        Same(items.ToString(), ef.Items.AsNoTracking().ToQueryString(), sql.ItemColumns, typeof(BenchmarkRow));
        Same(owners.ToString(), ef.Owners.AsNoTracking().ToQueryString(), sql.OwnerColumns, typeof(LobOwnerRow));
        Same(children.ToString(), ef.Children.AsNoTracking().ToQueryString(), sql.ChildColumns, typeof(LobChildRow));
    }

    [Theory]
    [InlineData(LobMode.Plain)]
    [InlineData(LobMode.Company)]
    [InlineData(LobMode.Secured)]
    public void TheHandWrittenReaderFillsWhatItSelects(LobMode mode)
    {
        using var environment = new LobEnvironment(mode, LobProvider.Sqlite);

        var row = new HandWrittenBaseline(environment.SqliteConnectionString!, mode).GetByKey(environment.TargetKey)!;

        Assert.Equal(LobEnvironment.TargetValue, row.Value);
        // The company and secured contexts name a user, so their rows have the user columns filled.
        var user = mode == LobMode.Plain ? null : "bench";
        Assert.Equal((user, user), (row.CreatedBy, row.ModifiedBy));
        Assert.Equal(mode == LobMode.Company, row.CompanyId is not null);
        Assert.Equal(mode == LobMode.Secured, row.TenantId is not null);
    }

    private static void Same(string frankenSpo, string efCore, string listed, Type dapperRow)
    {
        var expected = Selected(frankenSpo);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, Selected(efCore));
        Assert.Equal(expected, Sorted(listed.Split(", ")));
        // Dapper skips a column its row class has no property for.
        var properties = dapperRow.GetProperties().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(expected, column => Assert.Contains(column, properties));
    }

    // The column names of the first select list; a literal, such as the NULL in place of a withheld field, is no column.
    private static List<string> Selected(string statement)
    {
        var list = SelectList().Match(statement).Groups[1].Value;
        return Sorted(list.Split(',').Select(part => part.Trim()).Where(part => part.Contains('"'))
            .Select(part => QuotedName().Matches(part)[^1].Groups[1].Value));
    }

    private static List<string> Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];

    [GeneratedRegex(@"SELECT\s+(.*?)\s+FROM\s", RegexOptions.Singleline)]
    private static partial Regex SelectList();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedName();
}
