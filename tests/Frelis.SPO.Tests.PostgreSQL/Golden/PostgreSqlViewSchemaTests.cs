using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F19.2 on PostgreSQL: a view is written the way a table is, and a constant with no exact form is an activation error.</summary>
public sealed class PostgreSqlViewSchemaTests
{
    private static Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider Provider() =>
        new(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"));

    // The dialect has no schema: tables and views are both written bare and found through the connection's search_path (the application's
    // connection string), so a view is always created, read and dropped where the tables are.
    [Fact]
    public void ViewsAreWrittenTheWayTablesAreSoTheSearchPathPlacesBoth()
    {
        var provider = Provider();
        var create = ViewGolden.Render(provider);
        Assert.Contains("CREATE VIEW \"v_VdOpenView\" AS", create, StringComparison.Ordinal);
        Assert.Contains("FROM \"VdInvoice\"", create, StringComparison.Ordinal);
        Assert.Contains("FROM \"v_VdOpenView\"", create, StringComparison.Ordinal);
        // No schema before a view or table name (column references such as "t"."Id" are aliases, not schemas).
        Assert.DoesNotMatch(@"(CREATE VIEW|DROP VIEW|FROM|JOIN)\s+""[^""]+""\.""", create);
        Assert.Contains("DROP VIEW \"v_VdOpenView\";", ViewGolden.RenderDrops(provider), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x0000)]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    public void ATextThatHasNoExactFormIsAnActivationErrorWithoutTheValue(int code)
    {
        var text = "marker-" + (char)code + "-end";
        VdHandModule.Next = [ViewDefinitionTests.Hand("24", "Bad", s => s.Query<VdInvoice>().Where(i => i.Number == text).Select(i => new VdRow { Id = i.Id, Number = i.Number }))];
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdHandModule>().Build(Provider()));
        Assert.Equal(SpoModelException.ViewDefinitionNotSupported, error.Code);
        Assert.Contains("Bad", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("marker", error.Message, StringComparison.Ordinal);
    }
}
