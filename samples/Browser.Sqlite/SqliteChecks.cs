using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Microsoft.Data.Sqlite;
using Microsoft.JSInterop;

namespace Frelis.SPO.Samples.BrowserSqlite;

internal static class SqliteChecks
{
    private const string AsyncMemory = "Data Source=spo-async;Mode=Memory;Cache=Shared;Pooling=False";
    private const string SyncMemory = "Data Source=spo-sync;Mode=Memory;Cache=Shared;Pooling=False";
    private const string SnapshotLabel = "Saved in OPFS";

    internal static string ReadNativeVersion()
    {
        using var connection = new SqliteProvider().Open("Data Source=:memory:;Pooling=False");
        using var statement = connection.CreateCommand();
        statement.CommandText = "PRAGMA foreign_keys";
        Require(statement.ExecuteScalar() is 1L, "The browser provider did not enforce foreign keys.");
        statement.CommandText = """
            CREATE TABLE fk_parent (Id INTEGER PRIMARY KEY);
            CREATE TABLE fk_child (ParentId INTEGER NOT NULL REFERENCES fk_parent(Id));
            """;
        statement.ExecuteNonQuery();
        statement.CommandText = "INSERT INTO fk_child (ParentId) VALUES (9)";
        Require(RefusesOrphan(statement), "SQLite accepted an invalid foreign key.");

        statement.CommandText = "SELECT sqlite_version()";
        return (string)statement.ExecuteScalar()!;
    }

    private static bool RefusesOrphan(SqliteCommand statement)
    {
        try
        {
            statement.ExecuteNonQuery();
            return false;
        }
        catch (SqliteException failure) when (failure.SqliteExtendedErrorCode == 787) // SQLITE_CONSTRAINT_FOREIGNKEY
        {
            return true;
        }
    }

    internal static async Task VerifyAsync()
    {
        var model = BuildModel();
        await using var anchor = model.OpenObjectSpace(AsyncMemory);
        Seed(anchor);
        await anchor.CommitChangesAsync();

        await using (var update = model.OpenObjectSpace(AsyncMemory))
        {
            var first = await update.GetObjectByKeyAsync<BrowserRow>(1)
                ?? throw new InvalidOperationException("Async key lookup missed the committed row.");
            Require(first.Label == "First" && first.Rank == 1, "Async key lookup returned the wrong values.");
            first.Rank = 3;
            await update.CommitChangesAsync();
        }

        await using (var read = model.OpenObjectSpace(AsyncMemory))
        {
            var rows = await ActiveRows(read).ToListAsync();
            VerifyOrder(rows);
            read.Delete(rows[0]);
            await read.CommitChangesAsync();
        }

        await using var verify = model.OpenObjectSpace(AsyncMemory);
        Require(await verify.GetObjectByKeyAsync<BrowserRow>(1) is null, "Async delete left the row in SQLite.");
        VerifyRemaining(await verify.Query<BrowserRow>().OrderBy(row => row.Id).ToListAsync());
    }

    internal static async Task<string> VerifySyncBrowserGuardsAsync()
    {
        var model = BuildModel();
        await using var anchor = model.OpenObjectSpace(SyncMemory);
        Seed(anchor);
        await anchor.CommitChangesAsync();
        anchor.CreateObject<BrowserRow>(4).Label = "Pending";

        await using var reader = model.OpenObjectSpace(SyncMemory);
        // Probe the annotated database calls independently after an async setup transaction.
#pragma warning disable CA1416
        var refusals = new[]
        {
            RequireBrowserRefusal("CommitChanges", () => anchor.CommitChanges()),
            RequireBrowserRefusal("GetObjectByKey", () => reader.GetObjectByKey<BrowserRow>(1)),
            RequireBrowserRefusal("LINQ enumeration", () => ActiveRows(reader).ToList()),
        };
#pragma warning restore CA1416
        Require(await reader.GetObjectByKeyAsync<BrowserRow>(4) is null, "Refused sync commit wrote its pending row.");
        return string.Join(" / ", refusals);
    }

    private static string RequireBrowserRefusal(string operation, Action attempt)
    {
        try
        {
            attempt();
        }
        catch (SpoObjectSpaceException failure) when (failure.Code == SpoObjectSpaceException.SyncCallInBrowser)
        {
            return $"{operation} {failure.Code}: {failure.Message}";
        }
        throw new InvalidOperationException($"{operation} returned without the browser guard.");
    }

    internal static async Task<string> VerifySnapshotAsync(IJSRuntime js)
    {
        await using var storage = await js.InvokeAsync<IJSObjectReference>("import", "./storage.js");
        var snapshot = await storage.InvokeAsync<byte[]?>("readSnapshot");
        var path = Path.Combine(Path.GetTempPath(), "spo-browser-probe.db");
        var connectionString = $"Data Source={path};Pooling=False";
        var model = BuildModel();

        if (snapshot is not null)
        {
            await File.WriteAllBytesAsync(path, snapshot);
            await using var loaded = model.OpenObjectSpace(connectionString);
            var row = await loaded.GetObjectByKeyAsync<BrowserRow>(7);
            Require(row is { Label: SnapshotLabel, Rank: 42 }, "The restored database did not contain the committed row.");
            return "restored";
        }

        await using (var writer = model.OpenObjectSpace(connectionString))
        {
            var row = writer.CreateObject<BrowserRow>(7);
            (row.Label, row.Rank) = (SnapshotLabel, 42);
            await writer.CommitChangesAsync();
        }

        // Closing the last unpooled SQLite connection checkpoints the file before its bytes are copied.
        await storage.InvokeVoidAsync("writeSnapshot", await File.ReadAllBytesAsync(path));
        return "saved";
    }

    private static SpoModel BuildModel() => new SpoModelBuilder()
        .AddModule<BrowserModule>()
        .UseSchemaMode(SpoSchemaMode.CreateOrCheck)
        .Build(new SqliteProvider());

    private static void Seed(ISpoObjectSpace space)
    {
        var first = space.CreateObject<BrowserRow>(1);
        (first.Label, first.Rank) = ("First", 1);
        var second = space.CreateObject<BrowserRow>(2);
        (second.Label, second.Rank) = ("Second", 2);
        var belowThreshold = space.CreateObject<BrowserRow>(3);
        (belowThreshold.Label, belowThreshold.Rank) = ("Third", 0);
    }

    private static IQueryable<BrowserRow> ActiveRows(ISpoObjectSpace space) =>
        space.Query<BrowserRow>().Where(row => row.Rank >= 2).OrderByDescending(row => row.Rank);

    private static void VerifyOrder(IReadOnlyList<BrowserRow> rows) =>
        Require(rows.Count == 2 && rows[0] is { Id: 1, Rank: 3 } && rows[1] is { Id: 2, Rank: 2 },
            "The committed update, LINQ filter or sort returned the wrong rows.");

    private static void VerifyRemaining(IReadOnlyList<BrowserRow> rows) =>
        Require(rows.Count == 2 && rows[0].Id == 2 && rows[1].Id == 3, "The remaining rows did not match the database.");

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
