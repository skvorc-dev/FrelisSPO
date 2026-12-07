using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlCheckOnlyCollationTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    [ConformanceFact]
    public void OrderByOnCheckOnlyTableWithoutCollateMatchesLinqOrdinalOrder()
    {
        // Table created by hand with database default collation (no COLLATE "C" in DDL)
        Db.Execute(Db.Ddl(
            "CREATE TABLE \"Shipment\" (" +
            "\"Id\" BLOB NOT NULL, " +
            "\"CreatedAt\" TICKS NOT NULL, " +
            "\"ModifiedAt\" TICKS NOT NULL, " +
            "\"IsDeleted\" BOOL NOT NULL, " +
            "\"DeletedAt\" TICKS, " +
            "\"Version\" INTEGER NOT NULL, \"CreatedBy\" TEXT250, \"ModifiedBy\" TEXT250, \"DeletedBy\" TEXT250, " +
            "\"Code\" TEXT NOT NULL, " +
            "\"Weight\" INT32, " +
            "PRIMARY KEY (\"Id\"))"));

        var builder = new SpoModelBuilder()
            .AddModule<ShipmentModule>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly);

        using var space = builder.Build(NewProvider()).OpenObjectSpace();

        var codes = new[] { "a", "B", "b", "Z" };
        foreach (var code in codes)
        {
            var shipment = space.CreateObject<Shipment>();
            shipment.Code = code;
            shipment.Weight = 1;
        }
        space.CommitChanges();

        var linqExpected = codes.OrderBy(c => c, StringComparer.Ordinal).ToList();
        var queryResults = space.Query<Shipment>().OrderBy(s => s.Code).Select(s => s.Code).ToList();

        Assert.Equal(linqExpected, queryResults);
        Assert.Equal(["B", "Z", "a", "b"], queryResults);
    }
}
