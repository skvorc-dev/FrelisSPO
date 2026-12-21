using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.MiddleTier.Client;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

public sealed class RemoteKeyedStatementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparateRemoteGetsShareTheServerStatementAndBindTheirOwnKeys(bool auditReads)
    {
        var builder = new SpoModelBuilder().AddModule<ClientModule>().UseMiddleTierRequestLog();
        if (auditReads)
            builder.UseAudit(SpoAuditLevel.Reads, o => o.NoSeals());
        var definition = builder.Define();
        await using var host = await ClientHost.StartAsync(o => o.Expose<ClInvoice>(), definition: definition, layer: o => o.AllowSystemObjectSpace = true);
        var serverFactory = host.Services.GetRequiredService<ISpoObjectSpaceFactory>();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await using var seed = serverFactory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "alice") });
        seed.CreateObject<ClInvoice>(first).Number = "first";
        seed.CreateObject<ClInvoice>(second).Number = "second";
        await seed.CommitChangesAsync();
        var cache = Assert.IsType<SpoObjectSpace>(seed).Model.StatementCache!;
        var (hits, misses) = (cache.Hits, cache.Misses);

        await using var provider = ClientHost.Client(host.Server, definition: definition);
        var factory = provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();
        await using (var read = await factory.CreateObjectSpaceAsync())
            Assert.Equal("first", (await read.GetObjectByKeyAsync<ClInvoice>(first))?.Number);
        Assert.Equal((hits, misses + 1), (cache.Hits, cache.Misses));
        using (var read = factory.CreateObjectSpace())
            Assert.Equal("second", read.GetObjectByKey<ClInvoice>(second)?.Number);
        Assert.Equal((hits + 1, misses + 1), (cache.Hits, cache.Misses));

        if (auditReads)
        {
            using var audit = serverFactory.CreateSystemObjectSpace("read audit verification");
            foreach (var key in new[] { first, second })
            {
                // ReadsOf selects by the stored audit key text, proving that it names the actual returned key.
                var entry = Assert.Single(audit.Audit.ReadsOf<ClInvoice>(key));
                Assert.Equal("alice", entry.Actor);
                Assert.Equal("get-by-key", entry.FilterText);
                Assert.Equal(1, entry.RowCount);
                Assert.False(entry.KeysTruncated);
            }
        }
    }
}
