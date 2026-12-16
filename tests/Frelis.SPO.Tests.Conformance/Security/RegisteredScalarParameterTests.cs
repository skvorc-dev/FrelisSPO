using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

public abstract class RegisteredScalarParameterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>()
        .RegisterQueryFunction(new SpoQueryFunctionRegistration("RemoveLabel", typeof(string), [typeof(string), typeof(string)],
            new Dictionary<string, string>
            {
                ["SQLite"] = "replace({0}, {1}, '')",
                ["PostgreSQL"] = "replace({0}, {1}, '')",
                ["SQL Server"] = "replace({0}, {1}, '')",
            }))
        .Build(NewProvider());

    [ConformanceFact]
    public void TextJsonAndLinqSendTheSameTypedParametersForARegisteredCall()
    {
        const string label = "O'Keefe; review -- %_";
        using var model = Model();
        using var space = Open(model);
        space.CreateObject<EqRow>().Title = "keep:" + label;
        space.CreateObject<EqRow>().Title = "other:" + label;
        space.CommitChanges();

        var query = space.Query<EqRow>();
        var expression = query.Where(row => SpoQueryFunctions.Call<string>("RemoveLabel", row.Title, label) == "keep:");
        var parsed = SpoFilter.Parse<EqRow>("RemoveLabel(Title, ?) eq ?", [label, "keep:"]);
        var saved = SpoFilter.FromJson<EqRow>(parsed.ToJson());

        var rendered = expression.ToSqlString();
        Assert.Contains("replace(", rendered.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(label, rendered.Text, StringComparison.Ordinal);
        Assert.True(rendered.Parameters.Count(p => p.Type == typeof(string)) >= 2);
        Assert.Equal("keep:" + label, Assert.Single(expression).Title);

        foreach (var filter in new[] { parsed, saved })
        {
            var filtered = query.Where(filter);
            var statement = filtered.ToSqlString();
            Assert.Equal(rendered.Text, statement.Text);
            Assert.Equal(rendered.Parameters, statement.Parameters);
            Assert.Equal("keep:" + label, Assert.Single(filtered).Title);
        }
    }

    [ConformanceFact]
    public void ATextCallForAnUnregisteredFunctionIsRefusedAtBinding()
    {
        using var model = Model();
        using var space = Open(model);
        var parsed = SpoFilter.Parse<EqRow>("UnknownLabel(Title, ?) eq ?", ["owner's note", "keep:"]);
        var saved = SpoFilter.FromJson<EqRow>(parsed.ToJson());

        foreach (var filter in new[] { parsed, saved })
        {
            var refusal = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(filter).ToSqlString());
            Assert.DoesNotContain("replace(", refusal.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
