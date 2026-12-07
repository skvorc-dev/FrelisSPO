using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>SQLite-only parts of CONN-01: the original failure, the connection hook and foreign-key enforcement on the application's connection.</summary>
public sealed class ApplicationConnectionSqliteTests : IDisposable
{
    private readonly SqliteDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private SpoModel Model(SqliteProvider provider) => new SpoModelBuilder().AddModule<SaveHookModule>().Build(provider);

    private SpoModel Prepared(SqliteProvider provider)
    {
        var model = Model(provider);
        model.OpenObjectSpace(_db.ConnectionString).Dispose();
        return model;
    }

    [Fact]
    public void WithoutTheOverloadAWriteWhileTheApplicationHoldsAWriteTransactionIsLockedOut()
    {
        var model = Prepared(new SqliteProvider());
        using var app = new SqliteProvider().Open(_db.ConnectionString);
        using var transaction = app.BeginTransaction();
        using (var command = app.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO \"LiteNote\" (\"Id\", \"Text\", \"Rank\") VALUES (x'00112233445566778899aabbccddeeff', 'app', 1)";
            command.ExecuteNonQuery();
        }

        // The original failure: FrankenSPO opens its own connection to the same file and waits for the application's write lock.
        var ex = Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoLockTimeoutException>(() =>
        {
            using var space = model.OpenObjectSpace(_db.ConnectionString);
            space.CreateObject<LiteNote>(Guid.NewGuid());
            space.CommitChanges();
        });
        Assert.Contains("locked", Assert.IsType<SqliteException>(ex.InnerException).Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnTheApplicationsConnectionTheSameWriteSucceedsInsideItsTransaction()
    {
        var model = Prepared(new SqliteProvider());
        using var app = new SqliteProvider().Open(_db.ConnectionString);
        using var transaction = app.BeginTransaction();
        using (var command = app.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO \"LiteNote\" (\"Id\", \"Text\", \"Rank\") VALUES (x'00112233445566778899aabbccddeeff', 'app', 1)";
            command.ExecuteNonQuery();
        }

        using (var space = model.OpenObjectSpace(app, transaction))
        {
            space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "shared";
            space.CommitChanges();
        }
        transaction.Commit();

        Assert.Equal(2L, _db.Scalar("SELECT count(*) FROM \"LiteNote\""));
    }

    [Fact]
    public void TheConnectionHookRunsOncePerApplicationConnection()
    {
        var calls = 0;
        var provider = new SqliteProvider(options => options.OnConnectionOpened(_ => calls++));
        var model = Prepared(provider);
        calls = 0;
        using var app = new SqliteConnection(_db.ConnectionString);
        app.Open();

        model.OpenObjectSpace(app).Dispose();
        model.OpenObjectSpace(app).Dispose();
        using var other = new SqliteConnection(_db.ConnectionString);
        other.Open();
        model.OpenObjectSpace(other).Dispose();

        Assert.Equal(2, calls);
    }

    [Fact]
    public void ForeignKeysAreSwitchedOnOutsideATransaction()
    {
        var model = Prepared(new SqliteProvider());
        using var app = new SqliteConnection(_db.ConnectionString);
        app.Open();
        using (var off = app.CreateCommand())
        {
            off.CommandText = "PRAGMA foreign_keys = OFF";
            off.ExecuteNonQuery();
        }

        model.OpenObjectSpace(app).Dispose();

        using var command = app.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public void ForeignKeysThatAreOffInsideATransactionFailWithTheSettingsCode()
    {
        var model = Prepared(new SqliteProvider());
        using var app = new SqliteConnection(_db.ConnectionString);
        app.Open();
        using (var off = app.CreateCommand())
        {
            off.CommandText = "PRAGMA foreign_keys = OFF";
            off.ExecuteNonQuery();
        }
        using var transaction = app.BeginTransaction();

        var ex = Assert.Throws<SpoApplicationConnectionException>(() => model.OpenObjectSpace(app, transaction));

        Assert.Equal("SPO1064", ex.Code);
        Assert.Equal(SpoApplicationConnectionKind.SettingsNotApplied, ex.Kind);
    }

    [Fact]
    public void ATransactionThatAlreadyEndedFailsWithTheMismatchCode()
    {
        var model = Prepared(new SqliteProvider());
        using var app = new SqliteProvider().Open(_db.ConnectionString);
        var transaction = app.BeginTransaction();
        transaction.Commit();

        Assert.Equal("SPO1063", Assert.Throws<SpoApplicationConnectionException>(() => model.OpenObjectSpace(app, transaction)).Code);
    }
}
