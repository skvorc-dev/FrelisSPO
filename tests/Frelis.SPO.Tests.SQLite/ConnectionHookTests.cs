using System.Globalization;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Localization;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// A lite entity, so Delete is a real DELETE that the child table's foreign key cascades from.
[SpoEntity("a4c1e7f2-9b3d-4e85-8f16-2d7b0c5e9a31")]
public partial class Account : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class AccountModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Account.SpoMetadata];
}

public sealed class ConnectionHookTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-hook-{Guid.NewGuid():N}.db");
    private string ConnectionString => $"Data Source={_path};Pooling=False";

    // The application's functions and collation. They must be deterministic to be used in an index expression.
    private static void RegisterApp(SqliteConnection connection)
    {
        connection.CreateFunction<string?, string?>("app_lower", s => s?.ToLowerInvariant(), isDeterministic: true);
        connection.CreateCollation("app_collation", (a, b) => string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant()));
    }

    public void Dispose()
    {
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
    }

    // Hand-written schema that needs the application's functions: an expression index and a child table with its collation.
    private void CreateSchema()
    {
        using var raw = new SqliteConnection(ConnectionString);
        raw.Open();
        RegisterApp(raw);
        Run(raw, """
            CREATE TABLE "Account" ("Id" BLOB NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("Id"));
            CREATE UNIQUE INDEX "ux_account_name" ON "Account" (app_lower("Name"));
            CREATE TABLE "Tag" ("Id" INTEGER PRIMARY KEY, "AccountId" BLOB NOT NULL REFERENCES "Account" ("Id") ON DELETE CASCADE,
            "Label" TEXT NOT NULL COLLATE app_collation);
            """);
    }

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var raw = new SqliteConnection(ConnectionString);
        raw.Open();
        RegisterApp(raw);
        using var command = raw.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private ISpoObjectSpace Open(SqliteProvider provider) =>
        new SpoModelBuilder().AddModule<AccountModule>().UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Build(provider).OpenObjectSpace(ConnectionString);

    private static SqliteProvider WithHook() => new(o => o.OnConnectionOpened(RegisterApp));

    [Fact]
    public void WithoutTheHookAddFailsOnTheExpressionIndex()
    {
        CreateSchema();
        using var space = Open(new SqliteProvider());
        space.CreateObject<Account>().Name = "Ann";
        Assert.Throws<SqliteException>(() => space.CommitChanges());
    }

    [Fact]
    public void WithoutTheHookDeleteFailsOnTheExpressionIndex()
    {
        CreateSchema();
        Guid id;
        using (var seed = Open(WithHook()))
        {
            var account = seed.CreateObject<Account>();
            account.Name = "Ann";
            id = account.Id;
            seed.CommitChanges();
        }

        using var space = Open(new SqliteProvider());
        space.Delete(space.GetObjectByKey<Account>(id)!);
        Assert.Throws<SqliteException>(() => space.CommitChanges());
    }

    [Fact]
    public void WithTheHookAddUniqueViolationAndCascadingDeleteWork()
    {
        CreateSchema();
        Guid id;
        using (var space = Open(WithHook()))
        {
            var account = space.CreateObject<Account>();
            account.Name = "Ann";
            id = account.Id;
            space.CommitChanges();
        }

        using (var clash = Open(WithHook()))
        {
            clash.CreateObject<Account>().Name = "ANN";
            var ex = Assert.Throws<SpoUniqueViolationException>(() => clash.CommitChanges());
            Assert.Equal(SpoUniqueViolationException.ErrorCode, ex.Code);
            Assert.Equal("ux_account_name", ex.Constraint);
            Assert.IsType<SqliteException>(ex.InnerException);
        }

        using (var raw = new SqliteConnection(ConnectionString))
        {
            raw.Open();
            RegisterApp(raw);
            Run(raw, $"INSERT INTO \"Tag\" (\"AccountId\", \"Label\") VALUES (X'{Convert.ToHexString(id.ToByteArray(bigEndian: true))}', 'Vip')");
        }
        Assert.Equal(1L, Scalar("SELECT count(*) FROM \"Tag\""));

        using (var space = Open(WithHook()))
        {
            space.Delete(space.GetObjectByKey<Account>(id)!);
            space.CommitChanges();
        }

        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"Account\""));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"Tag\""));
    }

    [Fact]
    public void TheHookRunsOncePerOpenedConnectionIncludingTheCheckOnlyOne()
    {
        CreateSchema();
        var calls = 0;
        var provider = new SqliteProvider(o => o.OnConnectionOpened(connection =>
        {
            calls++;
            RegisterApp(connection);
        }));

        using (var space = Open(provider))
            Assert.Empty(space.Query<Account>().ToList());
        Assert.Equal(1, calls);

        provider.Open(ConnectionString).Dispose();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void TheHookRunsBeforeAnyFrankenSpoSql()
    {
        CreateSchema();
        string? journalInHook = null;
        var provider = new SqliteProvider(o => o.OnConnectionOpened(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode";
            journalInHook = (string)command.ExecuteScalar()!;
        }));

        provider.Open(ConnectionString).Dispose();

        // FrankenSPO switches a file database to WAL after the hook, so the hook still sees the SQLite default.
        Assert.Equal("delete", journalInHook);
        Assert.Equal("wal", Scalar("PRAGMA journal_mode")?.ToString());
    }

    [Fact]
    public void AFailingHookDisposesTheConnectionAndKeepsTheInnerException()
    {
        var inner = new InvalidOperationException("the application's hook broke");
        var provider = new SqliteProvider(o => o.OnConnectionOpened(_ => throw inner));

        var ex = Assert.Throws<SpoConnectionHookException>(() => provider.Open(ConnectionString));
        Assert.Equal("SPO1023", ex.Code);
        Assert.Same(inner, ex.InnerException);
    }

    [Fact]
    public void AConnectionFailureUsesTheApplicationTranslationWithoutExposingTheInnerMessage()
    {
        var culture = CultureInfo.GetCultureInfo("nl-NL");
        SpoLocalization.RegisterCulture(culture, new Dictionary<string, string>
        {
            ["SqliteMessages.ConnectionHookFailed"] = "De verbinding is niet beschikbaar.",
        });
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = culture;
            var inner = new InvalidOperationException("private-hook-value-canary");
            var provider = new SqliteProvider(o => o.OnConnectionOpened(_ => throw inner));
            var failure = Assert.Throws<SpoConnectionHookException>(() => provider.Open(ConnectionString));
            Assert.Equal("SPO1023", failure.Code);
            Assert.Equal("De verbinding is niet beschikbaar.", failure.Message);
            Assert.Same(inner, failure.InnerException);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void TheParameterlessProviderHasNoHook()
    {
        CreateSchema();
        using var connection = new SqliteProvider().Open(ConnectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys";
        Assert.Equal(1L, command.ExecuteScalar());
    }
}
