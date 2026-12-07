using Npgsql;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Conformance.Security;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Security;

public sealed class PostgreSqlConnectionHookInjectionTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private static SpoStorageFormats TextFormats => new()
    {
        Guid = SpoGuidFormat.TextLower,
        DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
        DateTime = SpoDateTimeFormat.TextUtc,
        Enum = SpoEnumFormat.TextCamelCase,
    };

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<FormatModule>().UseStorageFormats(TextFormats)
            .Build(NewProvider()).OpenObjectSpace();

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

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.Payloads), MemberType = typeof(ValueInjectionTests))]
    public void ConnectionHookDoesNotTurnPayloadsIntoSql(string payload)
    {
        if (payload.Contains('\0'))
            return; // PostgreSQL text/varchar does not support the null character (0x00)

        Db.Execute("CREATE OR REPLACE FUNCTION app_lower(val text) RETURNS text AS $$ SELECT lower(val); $$ LANGUAGE sql IMMUTABLE;");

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

        // The application's function receives the payload as a bound value and returns it lower-cased, never as SQL text.
        var result = ((PostgreSqlDatabase)Db).Scalar("SELECT app_lower($1)", new NpgsqlParameter { Value = payload });
        Assert.Equal(payload.ToLowerInvariant(), result);
    }
}
