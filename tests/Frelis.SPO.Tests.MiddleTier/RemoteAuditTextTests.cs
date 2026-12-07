using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>The server's own check of the audit texts a commit carries (card P1.F26.47): a client that skips its check changes nothing.</summary>
public sealed class RemoteAuditTextTests
{
    private static Task<TestServerHost> StartAsync() => TestServerHost.StartAsync(
        o => o.Expose<MtOrder>(),
        definition: new SpoModelBuilder().AddModule<MiddleTierModule>().UseMiddleTierRequestLog().UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Define());

    // The entries of the caller's commits, or of one of them; two commits of the same millisecond have no order of their own.
    private static List<(string? Reason, string? Correlation)> Entries(TestServerHost host, SpoChangeSet? of = null)
    {
        using var connection = new SqliteConnection($"Data Source={host.DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT \"{AuditTables.Reason}\", \"{AuditTables.CorrelationId}\" FROM \"{AuditTables.AuditName}\" " +
            $"WHERE \"{AuditTables.EntityKey}\" IS NOT NULL AND \"{AuditTables.Actor}\" = 'u1'";
        if (of is not null)
        {
            command.CommandText += $" AND \"{AuditTables.EntityKey}\" = @key";
            command.Parameters.AddWithValue("@key", ((Guid)of.Entries[0].Key.ToClr(new SpoWireType(SpoWireKind.Guid, null, false))!).ToString("D"));
        }
        using var reader = command.ExecuteReader();
        var rows = new List<(string?, string?)>();
        while (reader.Read())
            rows.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        return rows;
    }

    [Fact]
    public async Task TheTextsOfACommitAreWrittenIntoItsAuditEntry()
    {
        await using var host = await StartAsync();

        var with = CommitWire.Insert("with") with { AuditReason = "from the wire", AuditCorrelationId = "trace-9" };
        var without = CommitWire.Insert("without");

        await CommitWire.CommitAsync(host, with);
        await CommitWire.CommitAsync(host, without);

        Assert.Equal(("from the wire", "trace-9"), Assert.Single(Entries(host, with)));
        Assert.Equal((null, null), Assert.Single(Entries(host, without)));
    }

    [Theory]
    [InlineData("a\nb", null)]
    [InlineData("", null)]
    [InlineData(null, "a\0b")]
    [InlineData("long", null)]
    [InlineData(null, "long")]
    public async Task AValueTheServerRefusesWritesNothing(string? reason, string? correlation)
    {
        await using var host = await StartAsync();
        var set = CommitWire.Insert("refused") with
        {
            AuditReason = reason == "long" ? new string('r', 1001) : reason,
            AuditCorrelationId = correlation == "long" ? new string('c', 201) : correlation,
        };

        var (status, error) = await CommitWire.FailAsync(host, set);

        Assert.NotEqual(200, status);
        Assert.Equal(SpoObjectSpaceException.AuditTextInvalid, error?.Code);
        Assert.Empty(Entries(host));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
    }
}
