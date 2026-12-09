using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class RegisteredQueryFunctionTests(SqliteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private SpoModel Model(bool denyTitle = false)
    {
        var builder = new SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>()
            .RegisterQueryFunction(new SpoQueryFunctionRegistration("StripText", typeof(string), [typeof(string), typeof(string)],
                new Dictionary<string, string> { ["SQLite"] = "replace({0}, {1}, '')" }))
            .RegisterQueryFunction(new SpoQueryFunctionRegistration("LongTitle", typeof(bool), [typeof(string), typeof(int)],
                new Dictionary<string, string> { ["SQLite"] = "length({0}) > {1}" }));
        if (denyTitle)
            builder.UseFieldAccess(new DenyTitle());
        return builder.Build(NewProvider());
    }

    private sealed class DenyTitle : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(EqRow.Title) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [Fact]
    public void RegisteredOperandsAreBoundAsValuesInLocalWhereAndOrdering()
    {
        const string hostile = "x' OR 1=1; --";
        var model = Model();
        using var space = Open(model);
        var first = space.CreateObject<EqRow>();
        first.Tag = 1;
        first.Title = "safe" + hostile;
        var second = space.CreateObject<EqRow>();
        second.Tag = 2;
        second.Title = "another";
        space.CommitChanges();

        var query = space.Query<EqRow>().Where(row => SpoQueryFunctions.Call<string>("StripText", row.Title, hostile) == "safe");
        var sql = query.ToSqlString().Text;
        Assert.Contains("replace(", sql, StringComparison.Ordinal);
        Assert.DoesNotContain(hostile, sql, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(query).Tag);
        var filter = SpoFilter.FromLambda<EqRow>(row => SpoQueryFunctions.Call<string>("StripText", row.Title, hostile) == "safe");
        Assert.Equal(1, Assert.Single(space.Query<EqRow>().Where(filter)).Tag);
        var json = filter.ToJson();
        Assert.DoesNotContain("replace(", json, StringComparison.Ordinal);
        var reloaded = SpoFilter.FromJson<EqRow>(json);
        Assert.Equal(filter, reloaded);
        Assert.Equal(1, Assert.Single(space.Query<EqRow>().Where(reloaded)).Tag);

        var parsed = SpoFilter.Parse<EqRow>("StripText(Title, ?) eq ?", [hostile, "safe"]);
        var parsedJson = SpoFilter.FromJson<EqRow>(parsed.ToJson());
        var title = hostile.Replace("'", "''", StringComparison.Ordinal);
        var quoted = SpoFilter.Parse<EqRow>($"StripText(Title, '{title}') eq 'safe'");
        Assert.Equal(parsed, parsedJson);
        foreach (var saved in new[] { parsed, parsedJson, quoted, reloaded })
        {
            var filtered = space.Query<EqRow>().Where(saved);
            Assert.Equal(sql, filtered.ToSqlString().Text);
            Assert.Equal(1, Assert.Single(filtered).Tag);
        }
        Assert.Throws<SpoQueryNotSupportedException>(() => parsed.ToPredicate<EqRow>(model, space.Context));

        Assert.Throws<SpoQueryNotSupportedException>(() => filter.ToPredicate<EqRow>(model, space.Context));

        Assert.Equal(new[] { 2, 1 }, space.Query<EqRow>()
            .OrderBy(row => SpoQueryFunctions.Call<string>("StripText", row.Title, hostile))
            .Select(row => row.Tag).ToArray());
    }

    [Fact]
    public void ProjectedFunctionsReadTheCurrentCapturedValue()
    {
        using var space = Open(Model());
        space.CreateObject<EqRow>().Title = "A-B";
        space.CommitChanges();

        var part = "-";
        IQueryable<string> Query() => space.Query<EqRow>().Select(row => SpoQueryFunctions.Call<string>("StripText", row.Title, part));
        Assert.Equal("AB", Assert.Single(Query()));
        part = "B";
        Assert.Equal("A-", Assert.Single(Query()));
    }

    [Fact]
    public void ARegisteredBooleanCanBeUsedAsAPredicate()
    {
        using var space = Open(Model());
        space.CreateObject<EqRow>().Title = "short";
        space.CreateObject<EqRow>().Title = "long enough";
        space.CommitChanges();

        var query = space.Query<EqRow>();
        Assert.Equal("long enough", Assert.Single(query.Where(row => SpoQueryFunctions.Call<bool>("LongTitle", row.Title, 5))).Title);
        var filter = SpoFilter.FromLambda<EqRow>(row => SpoQueryFunctions.Call<bool>("LongTitle", row.Title, 5));
        var loaded = SpoFilter.FromJson<EqRow>(filter.ToJson());
        Assert.Equal("long enough", Assert.Single(query.Where(loaded)).Title);
        Assert.Equal("long enough", Assert.Single(query.Where(SpoFilter.Parse<EqRow>("LongTitle(Title, 5)"))).Title);
        Assert.Equal("short", Assert.Single(query.Where(SpoFilter.Parse<EqRow>("not LongTitle(Title, ?) ", [5]))).Title);
    }

    [Fact]
    public void ARegisteredFunctionCannotProbeAWithheldOperand()
    {
        using var space = Db.OpenObjectSpace(Model(denyTitle: true), SpoExecutionContext.Create(b => b.UserId = "reader"));
        var error = Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<EqRow>()
            .Where(row => SpoQueryFunctions.Call<string>("StripText", row.Title, "x") == "safe").Count());
        Assert.Equal(nameof(EqRow.Title), error.Property);
    }

    [Theory]
    [InlineData("StripText.unknown")]
    [InlineData("StripText' OR 1=1")]
    [InlineData("Unregistered")]
    public void UnknownNamesAreRefusedBeforeRendering(string name)
    {
        using var space = Open(Model());
        var error = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>()
            .Where(row => SpoQueryFunctions.Call<string>(name, row.Title, "x") == "safe").ToSqlString());
        Assert.DoesNotContain(name, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Unregistered(Title) eq 'safe'")]
    [InlineData("StripText(Title) eq 'safe'")]
    [InlineData("StripText(Title, 'x', 'y') eq 'safe'")]
    [InlineData("StripText(Title, 1) eq 'safe'")]
    [InlineData("StripText(Tag, 'x') eq 'safe'")]
    [InlineData("StripText(MissingField, 'x') eq 'safe'")]
    [InlineData("StripText(Title, 'x') eq 1")]
    public void SavedTextCallNamesAndTypesAreCheckedDuringBinding(string text)
    {
        using var space = Open(Model());
        var parsed = SpoFilter.Parse<EqRow>(text);
        foreach (var saved in new[] { parsed, SpoFilter.FromJson<EqRow>(parsed.ToJson()) })
        {
            var error = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(saved).ToSqlString());
            Assert.DoesNotContain("replace(", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Unregistered", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("StripText.fake(Title, 'x') eq 'safe'")]
    [InlineData("StripText''(Title, 'x') eq 'safe'")]
    [InlineData("StripText;DROP(Title, 'x') eq 'safe'")]
    public void SavedTextRefusesAnInvalidLogicalName(string text)
    {
        var error = Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<EqRow>(text));
        Assert.DoesNotContain("StripText", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MismatchedTypesAreRefusedBeforeRendering()
    {
        using var space = Open(Model());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>()
            .Where(row => SpoQueryFunctions.Call<string>("StripText", row.Title, 1) == "safe").ToSqlString());
        var parsed = SpoFilter.Parse<EqRow>("StripText(Title, ?) eq 'safe'", [1]);
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(parsed).ToSqlString());
    }
}
