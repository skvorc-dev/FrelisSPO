using Frelis.SPO.Core.Diagnostics;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Diagnostics;

/// <summary>The names of the spans and their tags are a contract: a dashboard written against them keeps working (card P1.F23.2). A change needs the public API compatibility note.</summary>
[Collection(ProcessListenerCollection.Name)]
public sealed class SpoActivitiesTests
{
    [Fact]
    public void TheSourceAndEverySpanNameAreFrozen()
    {
        Assert.Equal("Frelis.SPO", SpoActivities.SourceName);
        Assert.Equal(SpoActivities.SourceName, SpoActivities.Source.Name);
        Assert.Equal(["spo.commit", "spo.query", "spo.load", "spo.get", "spo.migrate", "spo.bulk", "spo.raw", "spo.statement"], SpoActivities.SpanNames);
    }

    [Fact]
    public void EveryTagNameIsFrozen() =>
        Assert.Equal(
            ["db.system.name", "db.namespace", "db.operation.name", "db.collection.name", "db.query.text", "spo.entity", "spo.rows", "spo.objects.inserted", "spo.objects.updated",
             "spo.objects.deleted", "spo.datalayer", "error.type", "exception", "exception.type", "spo.error.code", "db.query.parameter.", "spo.retry"],
            SpoActivities.TagNames);

    [Theory]
    [InlineData("CommitChanges", "spo.commit")]
    [InlineData("Query", "spo.query")]
    [InlineData("AsEnumerable", "spo.query")]
    [InlineData("FindObject", "spo.query")]
    [InlineData("Load", "spo.load")]
    [InlineData("LoadDelayed", "spo.load")]
    [InlineData("GetObjectByKey", "spo.get")]
    [InlineData("GetObjectsByKey", "spo.get")]
    [InlineData("ExecuteUpdate", "spo.bulk")]
    [InlineData("ExecuteDelete", "spo.bulk")]
    [InlineData("ExecuteSql", "spo.raw")]
    [InlineData("SqlQuery", "spo.raw")]
    [InlineData("CreateObject", null)]
    [InlineData("IsModified", null)]
    public void TheCallsThatTouchTheDatabaseMapToOperationSpans(string call, string? span) => Assert.Equal(span, SpoActivities.SpanOf(call));

    [Theory]
    [InlineData("SQLite", "sqlite")]
    [InlineData("PostgreSQL", "postgresql")]
    [InlineData("SQL Server", "microsoft.sql_server")]
    public void TheSystemNameFollowsTheConvention(string provider, string name) => Assert.Equal(name, SpoActivities.SystemOf(provider));
}
