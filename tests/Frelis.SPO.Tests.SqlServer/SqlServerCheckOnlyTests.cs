using System.Data;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Schema creation and the schema check against a real SQL Server (card P1.F12.5).</summary>
public sealed class SqlServerCheckOnlyTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    // Order refers to Customer, which comes later in the model: its foreign key is added after both tables exist.
    private static readonly SchemaTable Order = new(
        "Order",
        [
            new SchemaColumn("Id", SpoStorageType.Int64, IsNullable: false),
            new SchemaColumn("CustomerId", SpoStorageType.Guid, IsNullable: false),
            new SchemaColumn("Placed", SpoStorageType.DateTimeOffset, IsNullable: false),
            new SchemaColumn("Day", SpoStorageType.DateOnly, IsNullable: true),
            new SchemaColumn("At", SpoStorageType.TimeOnly, IsNullable: true),
            new SchemaColumn("Paid", SpoStorageType.Boolean, IsNullable: false),
            new SchemaColumn("Weight", SpoStorageType.Double, IsNullable: true),
            new SchemaColumn("Scan", SpoStorageType.Binary, IsNullable: true),
            new SchemaColumn("Lines", SpoStorageType.Int32, IsNullable: false),
        ],
        ["Id"]) { ForeignKeys = [new SchemaForeignKey(["CustomerId"], "Customer", ["Id"])] };

    private static readonly SchemaModel Model = new([Order, SqlServerSchemaCheckTests.Customer]);

    private static SqlServerSpoConnection Open(SqlServerDatabase db) => (SqlServerSpoConnection)((ISpoProvider)db.CreateProvider()).Open();

    private static SqlServerDatabase Created(SqlServerFixture fixture)
    {
        var db = fixture.CreateDatabase();
        try
        {
            using var connection = Open(db);
            connection.EnsureSchema(Model, SpoSchemaMode.CreateOrCheck);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static IReadOnlyList<SpoSchemaDifference> Differences(SqlServerDatabase db, SpoSchemaMode mode = SpoSchemaMode.CheckOnly)
    {
        using var connection = Open(db);
        return Assert.Throws<SpoSchemaMismatchException>(() => connection.EnsureSchema(Model, mode)).Differences;
    }

    [ConformanceFact]
    public void CreateThenCheckIsCleanInEveryMode()
    {
        using var db = Created(fixture);

        using var connection = Open(db);
        connection.EnsureSchema(Model, SpoSchemaMode.CheckOnly);
        connection.EnsureSchema(Model, SpoSchemaMode.CreateOrCheck);
        Assert.Equal(2, db.Scalar($"SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{db.Schema}')"));
        Assert.Equal(1, db.Scalar($"SELECT COUNT(*) FROM sys.foreign_keys WHERE schema_id = SCHEMA_ID(N'{db.Schema}') AND name = N'fk_Order_CustomerId'"));
    }

    [ConformanceFact]
    public async Task TheAsyncPathCreatesAndChecksTheSame()
    {
        using var db = fixture.CreateDatabase();
        await using var connection = Open(db);

        await connection.EnsureSchemaAsync(Model, SpoSchemaMode.CreateOrCheck, CancellationToken.None);
        await connection.EnsureSchemaAsync(Model, SpoSchemaMode.CheckOnly, CancellationToken.None);

        Assert.Equal(2, db.Scalar($"SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{db.Schema}')"));
    }

    [ConformanceFact]
    public void CheckOnlyNeverCreatesAndReportsEveryMissingTable()
    {
        using var db = fixture.CreateDatabase();

        var differences = Differences(db);

        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, "Order"), new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, "Customer")], differences);
        Assert.Equal(0, db.Scalar($"SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{db.Schema}')"));
    }

    [ConformanceFact]
    public void TwoRowsWithNullInAUniqueNullableColumnAreAllowedAndTwoEqualValuesAreNot()
    {
        using var db = Created(fixture);
        var table = $"[{db.Schema}].[Customer]";
        string Insert(int n, string tax) => $"INSERT INTO {table} ([Id], [Name], [TaxNumber], [Balance]) VALUES ('00000000-0000-0000-0000-00000000000{n}', N'n', {tax}, 0)";

        db.Execute(Insert(1, "NULL"));
        db.Execute(Insert(2, "NULL"));
        db.Execute(Insert(3, "N'HR1'"));

        // 2601: a duplicate key row in a unique index. The typed error for it comes with the error map (card P1.F12.7).
        var ex = Assert.Throws<SqlException>(() => db.Execute(Insert(4, "N'HR1'")));
        Assert.Equal(2601, ex.Number);
        Assert.Equal(3, db.Scalar($"SELECT COUNT(*) FROM {table}"));
    }

    [ConformanceFact]
    public void CheckOnlyReportsAMissingColumnADifferentCollationAndADifferentFilterByName()
    {
        using var db = Created(fixture);
        var customer = $"[{db.Schema}].[Customer]";
        db.Execute($"ALTER TABLE {customer} DROP COLUMN [Balance]");
        db.Execute($"ALTER TABLE {customer} ALTER COLUMN [Name] nvarchar(max) COLLATE Latin1_General_100_CI_AS NOT NULL");
        db.Execute($"DROP INDEX [ux_Customer_TaxNumber] ON {customer}");
        db.Execute($"CREATE UNIQUE INDEX [ux_Customer_TaxNumber] ON {customer} ([TaxNumber])");

        var differences = Differences(db);

        Assert.Equal(
            [
                new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "Customer", "Name"),
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "Customer", "Balance"),
                new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "Customer", "TaxNumber"),
            ],
            differences);
    }

    [ConformanceFact]
    public void AnExtraColumnAndAChangedKeyAreReported()
    {
        using var db = Created(fixture);
        var order = $"[{db.Schema}].[Order]";
        db.Execute($"ALTER TABLE {order} ADD [Legacy] int NOT NULL CONSTRAINT [df_legacy] DEFAULT 0, [Loose] int NULL");
        db.Execute($"ALTER TABLE {order} DROP CONSTRAINT [df_legacy]");
        db.Execute($"ALTER TABLE {order} DROP CONSTRAINT [pk_Order]");

        Assert.Equal(
            [new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "Order", "Id"), new SpoSchemaDifference(SpoSchemaMismatchKind.ExtraColumn, "Order", "Legacy")],
            Differences(db));
        // CreateOrCheck on a schema that has tables only checks, and accepts no extra column.
        Assert.Equal(["Legacy", "Loose"], Differences(db, SpoSchemaMode.CreateOrCheck).Select(d => d.Column));
    }

    [ConformanceFact]
    public void TablesOfAnotherSchemaAreNotSeen()
    {
        using var db = Created(fixture);
        using var other = fixture.CreateDatabase();

        // The same database, another schema: it is empty for its provider, so CreateOrCheck creates the tables there too.
        using var connection = Open(other);
        connection.EnsureSchema(Model, SpoSchemaMode.CreateOrCheck);

        Assert.Equal(2, other.Scalar($"SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{other.Schema}')"));
        Assert.Equal(2, db.Scalar($"SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{db.Schema}')"));
    }

    [ConformanceFact]
    public void AFailedCreationLeavesNoTableBehind()
    {
        using var db = fixture.CreateDatabase();
        var broken = new SchemaModel([SqlServerSchemaCheckTests.Customer,
            new SchemaTable("Orphan", [new SchemaColumn("Id", SpoStorageType.Int32, false), new SchemaColumn("NoneId", SpoStorageType.Int32, false)], ["Id"])
            {
                ForeignKeys = [new SchemaForeignKey(["NoneId"], "Nowhere", ["Id"])],
            }]);
        using var connection = Open(db);

        Assert.Throws<SqlException>(() => connection.EnsureSchema(broken, SpoSchemaMode.CreateOrCheck));

        // DDL is transactional: the table created before the failing statement is gone again.
        Assert.Equal(0, db.Scalar($"SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{db.Schema}')"));
    }

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.CheckOnly, false)]
    [InlineData(SpoSchemaMode.CheckOnly, true)]
    [InlineData(SpoSchemaMode.CreateOrCheck, false)]
    [InlineData(SpoSchemaMode.CreateOrCheck, true)]
    public async Task AnIncompleteCatalogIsRecheckedAfterTheCreatorCommits(SpoSchemaMode mode, bool useApplicationTransaction)
    {
        using var db = fixture.CreateDatabase();
        var dialect = db.CreateProvider().Dialect;
        SchemaColumn[] columns = [new("Id", SpoStorageType.Int32, false)];
        var first = new SchemaTable("First", columns, ["Id"]);
        var second = new SchemaTable("Second", columns, ["Id"]);
        var model = new SchemaModel([first, second]);
        db.Execute(dialect.RenderCreateTable(first));

        // The visible prefix is stable until the test observes that the reader is waiting for the creator.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        await using var writer = new SqlConnection(db.ConnectionString);
        await using var check = new SqlConnection(db.ConnectionString);
        await using var observer = new SqlConnection(db.ConnectionString);
        await writer.OpenAsync(ct);
        await check.OpenAsync(ct);
        await observer.OpenAsync(ct);
        await using var writing = (SqlTransaction)await writer.BeginTransactionAsync(ct);
        await using var applicationTransaction = useApplicationTransaction ? (SqlTransaction)await check.BeginTransactionAsync(ct) : null;
        await SqlServerSchemaInitializer.LockCreationCore(writer, writing, dialect, shared: false, async: true, ct);

        await using var waiting = new SqlCommand("""
            SELECT COUNT(*) FROM sys.dm_tran_locks
            WHERE request_session_id = @reader AND resource_type = N'APPLICATION' AND request_status = N'WAIT'
            """, observer);
        waiting.Parameters.Add("@reader", SqlDbType.Int).Value = check.ServerProcessId;
        var pending = SqlServerSchemaInitializer.EnsureSchemaAsync(check, model, mode, dialect, ct, applicationTransaction);
        var observed = false;
        try
        {
            while (!pending.IsCompleted && !observed)
            {
                observed = await waiting.ExecuteScalarAsync(ct) is int count && count != 0;
                if (!observed)
                    await Task.Delay(20, ct);
            }
            if (observed)
            {
                await using var finish = new SqlCommand(dialect.RenderCreateTable(second), writer, writing);
                await finish.ExecuteNonQueryAsync(ct);
                await writing.CommitAsync(ct);
            }
        }
        finally
        {
            if (writing.Connection is not null)
                await writing.RollbackAsync(CancellationToken.None);
            await pending.WaitAsync(ct);
        }
        Assert.True(observed, "The incomplete catalog should wait for the in-flight schema creator.");
        if (applicationTransaction is not null)
        {
            await using var lockMode = new SqlCommand("SELECT APPLOCK_MODE(N'public', @resource, N'Transaction')", check, applicationTransaction);
            lockMode.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = SqlServerSchemaInitializer.CreationLockResource(dialect);
            Assert.Equal("NoLock", await lockMode.ExecuteScalarAsync(ct));
        }
    }

    [ConformanceFact]
    public async Task ManyInitializersOpeningAtOnceCreateAndCheckCleanly()
    {
        using var db = fixture.CreateDatabase();
        using var gate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
        {
            gate.Wait();
            for (var round = 0; round < 3; round++)
            {
                await using var connection = Open(db);
                var mode = round == 0 ? SpoSchemaMode.CreateOrCheck : (i % 2 == 0 ? SpoSchemaMode.CheckOnly : SpoSchemaMode.CreateOrCheck);
                if (i % 3 == 0)
                    connection.EnsureSchema(Model, mode);
                else
                    await connection.EnsureSchemaAsync(Model, mode, CancellationToken.None);
            }
        })).ToArray();

        gate.Set();
        await Task.WhenAll(tasks);

        Assert.Equal(2, db.Scalar($"SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{db.Schema}')"));
    }
}
