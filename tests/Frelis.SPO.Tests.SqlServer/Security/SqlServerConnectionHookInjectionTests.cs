using System.Data;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Conformance.Security;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Security;

/// <summary>
/// SQL Server connection hooks and server-side functions keep hostile payloads parameterized under text storage formats
/// (mirroring PostgreSQL and SQLite connection hook injection suites).
/// </summary>
public sealed class SqlServerConnectionHookInjectionTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private static SpoStorageFormats TextFormats => new()
    {
        Guid = SpoGuidFormat.TextLower,
        DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
        DateTime = SpoDateTimeFormat.TextUtc,
        Enum = SpoEnumFormat.TextCamelCase,
    };

    private ISpoObjectSpace Open(Action<SqlConnection>? onOpened = null) =>
        new SpoModelBuilder().AddModule<FormatModule>().UseStorageFormats(TextFormats)
            .Build(((SqlServerDatabase)Db).CreateProvider(o =>
            {
                if (onOpened is not null)
                    o.OnConnectionOpened(onOpened);
            })).OpenObjectSpace();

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
            return; // the SQL Server provider refuses the null character (0x00, SPO1026)

        var schema = ((SqlServerDatabase)Db).Schema;
        Db.Execute($"CREATE FUNCTION [{schema}].[app_echo](@val nvarchar(max)) RETURNS nvarchar(max) AS BEGIN RETURN CONCAT(N'echo:', @val); END");

        Guid id;
        using (var space = Open(conn =>
               {
                   using var cmd = conn.CreateCommand();
                   cmd.CommandText = "SET TEXTSIZE -1";
                   cmd.ExecuteNonQuery();
               }))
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

        // The schema-qualified function receives the payload as a bound parameter and returns it verbatim with prefix, never as SQL text.
        using var raw = new SqlConnection(Db.ConnectionString);
        raw.Open();
        using var scalar = raw.CreateCommand();
        scalar.CommandText = $"SELECT [{schema}].[app_echo](@p)";
        scalar.Parameters.Add(new SqlParameter("@p", SqlDbType.NVarChar, -1) { Value = payload });
        Assert.Equal("echo:" + payload, scalar.ExecuteScalar());
    }
}
