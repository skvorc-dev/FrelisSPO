using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The connection contract carries a key of several values on SQL Server too. The shared <c>KeyValueTests</c> use a key of a Guid and
/// a text, which is wider than a clustered key may be here (916 bytes, <c>SPO1104</c>); this key is a Guid and a number.
/// </summary>
public sealed class SqlServerCompositeKeyTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private static readonly SchemaTable Lines = new("Lines",
    [
        new("OrderId", SpoStorageType.Guid, false),
        new("Line", SpoStorageType.Int64, false),
        new("Quantity", SpoStorageType.Int32, false),
    ], ["OrderId", "Line"]);

    private ISpoConnection Open()
    {
        var connection = Db.OpenConnection(NewProvider());
        connection.EnsureSchema(new SchemaModel([Lines]), SpoSchemaMode.CreateOrCheck);
        return connection;
    }

    [ConformanceFact]
    public void ConnectionReadsUpdatesAndDeletesByAKeyOfSeveralValues()
    {
        using var connection = Open();
        var order = Guid.CreateVersion7();
        using (var tx = connection.BeginTransaction())
        {
            Assert.Empty(connection.Insert(tx, Lines, [order, 1L, 1]));
            Assert.Empty(connection.Insert(tx, Lines, [order, 2L, 2]));
            tx.Commit();
        }

        Assert.Equal(2, connection.ReadRow(Lines, new SpoKeyValue(order, 2L))![2]);
        Assert.Null(connection.ReadRow(Lines, new SpoKeyValue(order, 3L)));
        using (var tx = connection.BeginTransaction())
        {
            Assert.Equal(1, connection.Update(tx, Lines, new SpoKeyValue(order, 1L), [new("Quantity", 5)], null, null));
            Assert.Equal(1, connection.Delete(tx, Lines, new SpoKeyValue(order, 2L)));
            Assert.Equal(0, connection.Delete(tx, Lines, new SpoKeyValue(order, 2L)));
            tx.Commit();
        }

        Assert.Equal(5, connection.ReadRow(Lines, new SpoKeyValue(order, 1L))![2]);
        Assert.Null(connection.ReadRow(Lines, new SpoKeyValue(order, 2L)));
    }

    [ConformanceFact]
    public void AKeyWithTheWrongNumberOfValuesIsRejectedBeforeAnySql()
    {
        using var connection = Open();
        var order = Guid.CreateVersion7();
        Assert.Throws<ArgumentException>(() => connection.ReadRow(Lines, order));
        using var tx = connection.BeginTransaction();
        Assert.Throws<ArgumentException>(() => connection.Delete(tx, Lines, new SpoKeyValue(order, 1L, "extra")));
    }

    [ConformanceFact]
    public void TheSharedKeyOfAGuidAndATextIsRefusedAtActivation()
    {
        var wide = new SchemaTable("WideLines",
        [
            new("OrderId", SpoStorageType.Guid, false),
            new("Code", SpoStorageType.String, false),
        ], ["OrderId", "Code"]);
        using var connection = Db.OpenConnection(NewProvider());

        var refused = Assert.Throws<Frelis.SPO.Provider.SqlServer.SpoSqlServerActivationException>(
            () => connection.EnsureSchema(new SchemaModel([wide]), SpoSchemaMode.CreateOrCheck));

        Assert.Equal("SPO1104", refused.Code);
    }
}
