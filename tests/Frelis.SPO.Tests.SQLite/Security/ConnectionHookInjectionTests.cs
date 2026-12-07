using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance.Security;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Security;

// The S-40 connection hook is SQLite-only, so it stays out of the conformance suite.
public sealed class ConnectionHookInjectionTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-hk-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
    }

    private static SpoStorageFormats TextFormats => new()
    {
        Guid = SpoGuidFormat.TextLower,
        DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
        DateTime = SpoDateTimeFormat.TextUtc,
        Enum = SpoEnumFormat.TextCamelCase,
    };

    private static SqliteProvider HookedProvider() => new(o => o.OnConnectionOpened(connection =>
    {
        connection.CreateFunction<string?, string?>("app_lower", s => s?.ToLowerInvariant(), isDeterministic: true);
        connection.CreateCollation("app_collation", (a, b) => string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant()));
    }));

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<FormatModule>().UseStorageFormats(TextFormats)
            .Build(HookedProvider()).OpenObjectSpace($"Data Source={_path}");

    private static FormatRecord Record(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<FormatRecord>();
        created.Name = name;
        created.Note = name;
        created.Tone = Tint.Gold;
        created.Seen = new DateTimeOffset(2026, 12, 31, 23, 30, 15, 123, TimeSpan.Zero);
        created.Due = new DateTime(2026, 12, 31, 23, 30, 15, DateTimeKind.Utc);
        return created;
    }

    private static List<string> Names(IEnumerable<FormatRecord> rows) => [.. rows.Select(r => r.Name)];

    [Theory]
    [MemberData(nameof(ValueInjectionTests.Payloads), MemberType = typeof(ValueInjectionTests))]
    public void ConnectionHookDoesNotTurnPayloadsIntoSql(string payload)
    {
        Guid id;
        using (var space = Open())
        {
            id = Record(space, payload).Id;
            Record(space, "other");
            space.CommitChanges();
        }

        using (var check = Open())
        {
            Assert.Equal(payload, check.GetObjectByKey<FormatRecord>(id)!.Name);
            Assert.Equal(
                new[] { payload },
                Names(check.Query<FormatRecord>().Where(x => x.Name == payload).ToList()));
        }

        // The hook's function receives the payload as a bound value and returns it lower-cased, never as SQL text.
        using var connection = HookedProvider().Open($"Data Source={_path}");
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT app_lower($p)";
        command.Parameters.AddWithValue("$p", payload);
        Assert.Equal(payload.ToLowerInvariant(), command.ExecuteScalar());
    }
}
