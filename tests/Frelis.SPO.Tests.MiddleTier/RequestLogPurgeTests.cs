using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Frelis.SPO.Security;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

public sealed class RequestLogPurgeTests
{
    [Fact]
    public async Task ThePurgeOfTheRequestLogRunsOnAModelWithSecurity()
    {
        var definition = new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity()).AddModule<MiddleTierModule>().UseMiddleTierRequestLog().Define();
        var (app, _) = TestServerHost.Build(o => o.Expose<MtInvoice>(), definition: definition);
        await using var disposing = app;
        SpoSecurity.Create(definition, app.Services.GetRequiredService<ISpoObjectSpaceFactory>());
        app.MapSpoMiddleTier("/spo");
        await app.StartAsync();

        Assert.Equal(0, await app.Services.GetRequiredService<RequestLog>().PurgeAsync(TimeProvider.System.GetUtcNow(), default));
    }
}
