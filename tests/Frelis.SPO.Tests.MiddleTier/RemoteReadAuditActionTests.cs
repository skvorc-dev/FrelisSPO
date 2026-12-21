using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

public sealed class RemoteReadAuditActionTests
{
    [Fact]
    public async Task AnActionAuditsItsNormalObjectSpaceReadsOnceUnderTheCaller()
    {
        var definition = new SpoModelBuilder().AddModule<MiddleTierModule>().UseMiddleTierRequestLog()
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals()).Define();
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.Expose<MtOrder>();
            o.MapAction<CreateArgs, CreateResult>("ReadOrders", async (context, args, ct) =>
            {
                var query = context.ObjectSpace.Query<MtOrder>().Where(order => order.Name == args.Name);
                var orders = await query.ToListAsync(ct);
                return new CreateResult(orders.Count, "read");
            }, ActionJson.Default, ActionWire.Policy);
        }, definition: definition, services: ActionWire.Authorization);
        var order = await CommitWire.SeedAsync(host, "private-value");

        var answer = await ActionWire.RunAsync(host, "ReadOrders", ActionWire.Create("private-value"));
        Assert.Equal(1, answer.Number);

        using var connection = new SqliteConnection($"Data Source={host.DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT r.\"actor\", r.\"filter_text\", r.\"row_count\", k.\"entity_key\" FROM \"spo_audit_read\" r " +
            "JOIN \"spo_audit_read_key\" k ON k.\"read_id\" = r.\"id\" WHERE r.\"actor\" = 'u1'";
        using var rows = command.ExecuteReader();
        Assert.True(rows.Read());
        Assert.Equal("u1", rows.GetString(0));
        Assert.StartsWith("query:", rows.GetString(1), StringComparison.Ordinal);
        Assert.DoesNotContain("private-value", rows.GetString(1), StringComparison.Ordinal);
        Assert.Equal(1, rows.GetInt32(2));
        Assert.Equal(order.Id.ToString("D"), rows.GetString(3));
        Assert.False(rows.Read());
    }
}
