using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Remote;

public sealed class RegisteredQueryFunctionTests(SqliteRemoteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteRemoteFixture>
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>()
        .RegisterQueryFunction(new SpoQueryFunctionRegistration("StripText", typeof(string), [typeof(string), typeof(string)],
            new Dictionary<string, string> { ["SQLite"] = "replace({0}, {1}, '')" }))
        .Build(NewProvider());

    [Fact]
    public void RemoteFiltersBindTheRegisteredNameOnTheServer()
    {
        const string hostile = "x' OR 1=1; --";
        using var space = Open(Model());
        var row = space.CreateObject<EqRow>();
        row.Title = "safe" + hostile;
        row.Tag = 42;
        space.CommitChanges();

        var filter = SpoFilter.FromLambda<EqRow>(x => SpoQueryFunctions.Call<string>("StripText", x.Title, hostile) == "safe");
        var saved = SpoFilter.FromJson<EqRow>(filter.ToJson());
        Assert.Equal(42, Assert.Single(space.Query<EqRow>().Where(saved)).Tag);
        var parsed = SpoFilter.Parse<EqRow>("StripText(Title, ?) eq ?", [hostile, "safe"]);
        Assert.Equal(42, Assert.Single(space.Query<EqRow>().Where(parsed)).Tag);
        Assert.Equal(42, Assert.Single(space.Query<EqRow>()
            .Where(x => SpoQueryFunctions.Call<string>("StripText", x.Title, hostile) == "safe")).Tag);
    }

    [Fact]
    public void TheServerProjectsAndSortsRegisteredFunctions()
    {
        using var space = Open(Model());
        space.CreateObject<EqRow>().Title = "A-B";
        space.CreateObject<EqRow>().Title = "-CA";
        space.CommitChanges();

        var part = "-";
        IQueryable<string> Query() => space.Query<EqRow>()
            .OrderBy(row => SpoQueryFunctions.Call<string>("StripText", row.Title, part))
            .Select(row => SpoQueryFunctions.Call<string>("StripText", row.Title, part));
        Assert.Equal(["AB", "CA"], Query().ToArray());
        part = "A";
        Assert.Equal(["-B", "-C"], Query().ToArray());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>()
            .Select(row => SpoQueryFunctions.Call<string>("Unregistered", row.Title, part)).ToList());
    }

    [Fact]
    public void TheServerRefusesUnknownNamesAndMismatchedOperands()
    {
        using var space = Open(Model());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>()
            .Where(row => SpoQueryFunctions.Call<string>("Unregistered", row.Title, "x") == "safe").ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>()
            .Where(row => SpoQueryFunctions.Call<string>("StripText", row.Title, 1) == "safe").ToList());
        var parsed = SpoFilter.Parse<EqRow>("Unregistered(Title, 'x') eq 'safe'");
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(parsed).ToList());
    }
}
