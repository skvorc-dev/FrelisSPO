using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>What tells the model that a checked schema is unchanged (card P1.F12.5; D-117, D-122): the database identity and the schema token.</summary>
public sealed class SqlServerSchemaCheckOnceTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private static readonly SchemaModel Model = new([SqlServerSchemaCheckTests.Customer]);

    private static SqlServerSpoConnection Open(SqlServerDatabase db) => (SqlServerSpoConnection)((ISpoProvider)db.CreateProvider()).Open();

    [ConformanceFact]
    public void TheDatabaseIdentityNamesServerDatabaseAndSchemaAndIsTheSameOnEveryConnection()
    {
        using var db = fixture.CreateDatabase();
        using var first = Open(db);
        using var second = Open(db);

        var identity = first.DatabaseIdentity(SpoSchemaMode.CheckOnly);

        Assert.NotNull(identity);
        Assert.EndsWith($"|{db.DatabaseName}|{db.Schema}", identity, StringComparison.Ordinal);
        Assert.Equal(identity, second.DatabaseIdentity(SpoSchemaMode.CreateOrCheck));
        // Another schema of the same database is another identity: its tables are checked on their own.
        using var otherDatabase = fixture.CreateDatabase();
        using var other = Open(otherDatabase);
        Assert.NotEqual(identity, other.DatabaseIdentity(SpoSchemaMode.CheckOnly));
    }

    [ConformanceFact]
    public void TheSchemaTokenIsStableUntilTheSchemaChangesAlsoThroughAnotherConnection()
    {
        using var db = fixture.CreateDatabase();
        using var connection = Open(db);
        // No token while a model table is missing: that state is never one to skip the check for.
        Assert.Null(connection.ReadSchemaToken(Model, SpoSchemaMode.CheckOnly));
        connection.EnsureSchema(Model, SpoSchemaMode.CreateOrCheck);

        var token = connection.ReadSchemaToken(Model, SpoSchemaMode.CheckOnly);
        Assert.NotNull(token);
        Assert.Equal(token, connection.ReadSchemaToken(Model, SpoSchemaMode.CreateOrCheck));
        using (var again = Open(db))
            Assert.Equal(token, again.ReadSchemaToken(Model, SpoSchemaMode.CheckOnly));

        // A change made by another connection: a column, then only an index.
        db.Execute($"ALTER TABLE [{db.Schema}].[Customer] ADD [Extra] int NULL");
        var afterColumn = connection.ReadSchemaToken(Model, SpoSchemaMode.CheckOnly);
        Assert.NotEqual(token, afterColumn);
        Thread.Sleep(20); // the table's modify date has a resolution of a few milliseconds
        db.Execute($"CREATE INDEX [ix_extra] ON [{db.Schema}].[Customer] ([Extra])");
        Assert.NotEqual(afterColumn, connection.ReadSchemaToken(Model, SpoSchemaMode.CheckOnly));
    }

    [ConformanceFact]
    public void TheMigrationModesHaveNoToken()
    {
        using var db = fixture.CreateDatabase();
        using var connection = Open(db);
        connection.EnsureSchema(Model, SpoSchemaMode.CreateOrCheck);

        Assert.Null(connection.ReadSchemaToken(Model, SpoSchemaMode.RequireCurrent));
        Assert.Null(connection.ReadSchemaToken(Model, SpoSchemaMode.Migrate));
    }
}
