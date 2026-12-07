using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

/// <summary>
/// The member table of a remote ObjectSpace (D-164, card P1.F26.1): every member of <c>ISpoObjectSpace</c> and of the query surface has one row
/// in <c>site/middle-tier.md</c> with what a remote client does with it. A new member without a row fails here; a refused row is run and must
/// refuse before any call.
/// </summary>
public sealed class RemoteMemberTableTests
{
    // Queryable operators a client can write; the extension classes of the library are read by reflection.
    private static readonly string[] LinqOperators =
    [
        "Where", "Select", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Skip", "Take", "ToList", "First", "FirstOrDefault",
        "Single", "SingleOrDefault", "Count", "LongCount", "Any", "Sum", "Min", "Max", "Average", "Join", "GroupJoin", "GroupBy", "SelectMany",
        "Distinct", "All", "Contains", "Last", "LastOrDefault", "ElementAt", "ElementAtOrDefault",
    ];

    private static string PagePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "FrankenSPO.slnx")))
                return Path.Combine(dir.FullName, "site", "middle-tier.md");
        throw new InvalidOperationException("The repository root was not found.");
    }

    private static Dictionary<string, string> PageRows()
    {
        var text = File.ReadAllText(PagePath());
        var start = text.IndexOf("<!-- member-table:start -->", StringComparison.Ordinal);
        var end = text.IndexOf("<!-- member-table:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "site/middle-tier.md has no member table markers.");
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text[start..end].Split('\n'))
        {
            var cells = line.Split('|', StringSplitOptions.TrimEntries);
            if (cells.Length < 4 || !cells[1].StartsWith('`'))
                continue;
            Assert.True(rows.TryAdd(cells[1].Trim('`'), cells[2]), $"Duplicate row {cells[1]}.");
        }
        return rows;
    }

    private static IEnumerable<string> ObjectSpaceMembers()
    {
        var types = new[] { typeof(ISpoObjectSpace) }.Concat(typeof(ISpoObjectSpace).GetInterfaces());
        foreach (var type in types)
        {
            foreach (var method in type.GetMethods().Where(static m => !m.IsSpecialName))
                yield return method.Name;
            foreach (var property in type.GetProperties())
                yield return property.Name;
            foreach (var evt in type.GetEvents())
                yield return evt.Name;
        }
    }

    private static IEnumerable<string> QuerySurface() =>
        new[] { typeof(SpoQueryableExtensions), typeof(SpoServerCollectionExtensions) }
            .SelectMany(static t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(static m => m.Name)
            .Concat(LinqOperators);

    [Fact]
    public void EveryMemberOfTheObjectSpaceHasARow()
    {
        var rows = PageRows();
        var missing = ObjectSpaceMembers().Distinct().Where(name => !rows.ContainsKey(name)).Order().ToList();
        Assert.True(missing.Count == 0, "No row in site/middle-tier.md for: " + string.Join(", ", missing));
    }

    [Fact]
    public void EveryQueryOperatorHasARow()
    {
        var rows = PageRows();
        var missing = QuerySurface().Distinct().Where(name => !rows.ContainsKey(name)).Order().ToList();
        Assert.True(missing.Count == 0, "No row in site/middle-tier.md for: " + string.Join(", ", missing));
    }

    [Fact]
    public void EveryRowNamesAMemberAndOneOfTheFourKinds()
    {
        var known = ObjectSpaceMembers().Concat(QuerySurface()).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, kind) in PageRows())
        {
            Assert.True(known.Contains(name), $"Row {name} names no member.");
            Assert.Contains(kind, new[] { "local", "read", "commit", "refused" });
        }
    }

    [Fact]
    public void EveryRefusedRowIsRunAndEveryRunnableOneIsRefused()
    {
        var rows = PageRows();
        var refused = rows.Where(static r => r.Value == "refused").Select(static r => r.Key).Order().ToList();
        var invokers = Invokers();
        Assert.True(refused.All(invokers.ContainsKey), "No invoker for: " + string.Join(", ", refused.Where(r => !invokers.ContainsKey(r))));
        foreach (var name in invokers.Keys)
            Assert.Equal("refused", rows[name]);
    }

    public static TheoryData<string> RefusedMembers()
    {
        var data = new TheoryData<string>();
        foreach (var name in Invokers().Keys.Order())
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusedMembers))]
    public void ARefusedMemberThrowsBeforeAnyCallAndLeavesTheObjectSpaceUsable(string member)
    {
        var (space, remote) = RemoteTestKit.Open(async: false);
        var invoke = Invokers()[member];
        var failure = Assert.Throws<SpoObjectSpaceException>(() => invoke(space));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, failure.Code);
        Assert.Equal(["session"], remote.Calls);
        // Not stuck busy: the next call is accepted.
        Assert.NotNull(space.CreateObject<RmItem>());
        space.Dispose();
    }

    [Fact]
    public async Task ARefusedAsyncMemberFailsTheTaskBeforeAnyCall()
    {
        var (space, remote) = RemoteTestKit.Open();
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.GetForUpdateAsync<RmItem>(Guid.CreateVersion7(), SpoLockMode.Exclusive));
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.ExecuteInTransactionAsync(_ => Task.CompletedTask));
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.ExecuteSqlAsync("delete from x", new SpoSqlParameters()));
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.QueryRmItems().ExecuteDeleteAsync());
        Assert.Equal(["session"], remote.Calls);
    }

    [Fact]
    public void TheLocalMembersWorkWithoutACall()
    {
        var (space, remote) = RemoteTestKit.Open(async: false);
        var item = space.CreateObject<RmItem>();
        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.True(space.IsNewObject(item));
        item.Name = "a";
        Assert.Contains(item, space.ModifiedObjects);
        Assert.False(space.IsObjectToDelete(item));
        space.Delete(item);
        space.Rollback();
        space.Dispose();
        Assert.Equal(["session"], remote.Calls);
    }

    private static Dictionary<string, Action<ISpoObjectSpace>> Invokers()
    {
        var series = new SpoSeries(RmItem.SpoMetadata.Id, 2, [1]);
        return new Dictionary<string, Action<ISpoObjectSpace>>(StringComparer.Ordinal)
        {
            ["Purge"] = space => space.Purge(space.CreateObject<RmItem>()),
            ["Audit"] = space => _ = space.Audit,
            ["Files"] = space => _ = space.Files,
            ["LoadDelayed"] = space => space.LoadDelayed(space.CreateObject<RmItem>(), x => x.Name),
            ["LoadDelayedAsync"] = space => space.LoadDelayedAsync(space.CreateObject<RmItem>(), x => x.Name).GetAwaiter().GetResult(),
            ["GetForUpdate"] = space => space.GetForUpdate<RmItem>(Guid.CreateVersion7(), SpoLockMode.Exclusive),
            ["GetForUpdateAsync"] = space => space.GetForUpdateAsync<RmItem>(Guid.CreateVersion7(), SpoLockMode.Exclusive).GetAwaiter().GetResult(),
            ["SetNextNumber"] = space => space.SetNextNumber(series, 5),
            ["SetNextNumberAsync"] = space => space.SetNextNumberAsync(series, 5).GetAwaiter().GetResult(),
            ["AcceptSuppliedNumbers"] = space => space.AcceptSuppliedNumbers(),
            ["CheckNumbers"] = space => space.CheckNumbers<RmItem>(x => x.Number),
            ["CheckNumbersAsync"] = space => space.CheckNumbersAsync<RmItem>(x => x.Number).GetAwaiter().GetResult(),
            ["SqlQuery"] = space => space.SqlQuery<RmItem>("select 1", new SpoSqlParameters()),
            ["ExecuteSql"] = space => space.ExecuteSql("delete from x", new SpoSqlParameters()),
            ["ExecuteSqlAsync"] = space => space.ExecuteSqlAsync("delete from x", new SpoSqlParameters()).GetAwaiter().GetResult(),
            ["ExecuteInTransaction"] = space => space.ExecuteInTransaction(_ => { }),
            ["ExecuteInTransactionAsync"] = space => space.ExecuteInTransactionAsync(_ => Task.CompletedTask).GetAwaiter().GetResult(),
            ["ExecuteDelete"] = space => space.QueryRmItems().ExecuteDelete(),
            ["ExecuteDeleteAsync"] = space => space.QueryRmItems().ExecuteDeleteAsync().GetAwaiter().GetResult(),
            ["ExecuteUpdate"] = space => space.QueryRmItems().ExecuteUpdate(s => s.Set(x => x.Number, 1)),
            ["ExecuteUpdateAsync"] = space => space.QueryRmItems().ExecuteUpdateAsync(s => s.Set(x => x.Number, 1)).GetAwaiter().GetResult(),
            ["WithoutHooks"] = space => space.QueryRmItems().WithoutHooks().ToList(),
            ["IgnoreFilter"] = space => space.QueryRmItems().IgnoreFilter("x").ToList(),
            ["Join"] = space => space.QueryRmItems().Join(space.QueryRmItems(), a => a.Number, b => b.Number, (a, b) => a).ToList(),
            ["GroupJoin"] = space => space.QueryRmItems().GroupJoin(space.QueryRmItems(), a => a.Number, b => b.Number, (a, b) => a).ToList(),
            ["GroupBy"] = space => space.QueryRmItems().GroupBy(a => a.Number).ToList(),
            ["SelectMany"] = space => space.QueryRmItems().SelectMany(a => new[] { a }).ToList(),
            ["Distinct"] = space => space.QueryRmItems().Distinct().ToList(),
            ["AsEnumerable"] = space => space.QueryRmItems().AsEnumerable().ToList(),
            ["AsAsyncEnumerable"] = space => space.QueryRmItems().AsAsyncEnumerable().GetAsyncEnumerator().MoveNextAsync().AsTask().GetAwaiter().GetResult(),
            ["ToSqlString"] = space => space.QueryRmItems().ToSqlString(),
            ["CreateServerCollection"] = space => space.CreateServerCollection<RmItem>(q => q, 10),
        };
    }
}

internal static class RemoteQueryExtensions
{
    public static IQueryable<RmItem> QueryRmItems(this ISpoObjectSpace space) => space.Query<RmItem>();
}
