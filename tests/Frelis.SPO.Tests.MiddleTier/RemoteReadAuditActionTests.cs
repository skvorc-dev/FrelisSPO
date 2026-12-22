using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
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
    [Fact]
    public async Task AnActionCommitAuditsTheReadOfItsServerHookOnceUnderTheCaller()
    {
        var definition = new SpoModelBuilder().AddModule<MiddleTierModule>().AddModule<MtAuditHookModule>().UseMiddleTierRequestLog()
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals()).Define();
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.Expose<MtOrder>();
            o.MapAction<CreateArgs, CreateResult>("ReadDuringCommit", async (context, args, ct) =>
            {
                var trigger = context.ObjectSpace.CreateObject<MtAuditHookTrigger>();
                trigger.Name = args.Name;
                await context.ObjectSpace.CommitChangesAsync(ct);
                return new CreateResult(trigger.Matches, "read");
            }, ActionJson.Default, ActionWire.Policy);
        }, definition: definition, services: ActionWire.Authorization);
        _ = await CommitWire.SeedAsync(host, "private-value");
        var answer = await ActionWire.RunAsync(host, "ReadDuringCommit", ActionWire.Create("private-value"));
        Assert.Equal(1, answer.Number);

        using var connection = new SqliteConnection($"Data Source={host.DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM \"spo_audit_read\" WHERE \"actor\" = 'u1' AND \"filter_text\" LIKE 'aggregate:%'";
        Assert.Equal(1L, (long)command.ExecuteScalar()!);
    }

}

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de4")]
public partial class MtAuditHookTrigger : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Matches { get => field; set => SetPropertyValue(nameof(Matches), ref field, value); }

    protected override void OnSavingServer(SpoSavingContext save) => Matches = save.Space.Query<MtOrder>().Where(o => o.Name == Name).Count();
    protected override async ValueTask OnSavingServerAsync(SpoSavingContext save) => Matches = await save.Space.Query<MtOrder>().Where(o => o.Name == Name).CountAsync(save.CancellationToken);
}

public sealed class MtAuditHookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MtAuditHookTrigger.SpoMetadata];
}
