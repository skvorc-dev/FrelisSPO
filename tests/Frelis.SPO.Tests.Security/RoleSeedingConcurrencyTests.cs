using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Several instances seeding the roles of one tenant at once (card P1.F14.3, D-89) on every provider: the row lock of the tenant's version row takes
/// turns, so the roles and their edges are written once and no instance fails.
/// </summary>
public abstract class RoleSeedingConcurrencyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Instances = 4;

    private static void Roles(SpoSecurityRolesBuilder r)
    {
        r.Add("Sales.User");
        r.Add("Sales.Manager", implies: "Sales.User");
        r.Add("Sales.Admin").Administrative().Implies("Sales.Manager", "Sales.User");
        r.Add("Support.Agent");
    }

    private ISpoObjectSpaceFactory Factory(SpoModelDefinition definition)
    {
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
    }

    private sealed class FirstSeedTrace : ISpoTrace, IDisposable
    {
        private readonly ManualResetEventSlim release = new();
        private int reads;

        public bool IsActive { get; set; }
        internal int Reads => Volatile.Read(ref reads);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void CommandStart(SpoTraceCommand command)
        {
            var where = command.Sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase);
            if (where < 0 || command.Entity != typeof(SpoRole).FullName
                || !command.Sql.AsSpan(where).Contains(nameof(SpoRole.IsCodeDefined), StringComparison.OrdinalIgnoreCase))
                return;
            if (Interlocked.Increment(ref reads) == 1)
            {
                Entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(30));
            }
        }

        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) { }
        public void Message(SpoTraceEvent id, string message) { }
        internal void Release() => release.Set();
        public void Dispose() => release.Dispose();
    }

    [ConformanceFact]
    public async Task ConcurrentFirstUseSharesSeedingEvenWhenOneCallerCancels()
    {
        using var trace = new FirstSeedTrace();
        var definition = new SpoModelBuilder().UseSecurity(options => options.ExternalIdentity().Roles(Roles))
            .UseTenantMode().UseTrace(trace).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        var tenant = Guid.CreateVersion7();
        await security.SeedRolesAsync(tenant);
        var context = security.CreateContext(new SpoExternalIdentity { UserId = "admin", TenantId = tenant, Roles = ["Sales.Admin"] });
        trace.IsActive = true;

        using var cancellation = new CancellationTokenSource();
        var first = Task.Run(() => security.HasPermissionAsync(context, SpoSecurityOperations.SecurityManage, cancellation.Token));
        Task<bool>? second = null;
        try
        {
            await trace.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            second = Task.Run(async () =>
            {
                var pending = security.HasPermissionAsync(context, SpoSecurityOperations.SecurityManage);
                secondStarted.TrySetResult();
                return await pending;
            });
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
            cancellation.Cancel();
        }
        finally
        {
            trace.Release();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.True(await Assert.IsAssignableFrom<Task<bool>>(second));
        Assert.Equal(1, trace.Reads);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task SeedingFromSeveralInstancesAtOnceWritesTheRolesOnce(SecurityCase shape)
    {
        var tenants = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.Roles(Roles);
        }).UseTenantMode().UseAudit(SpoAuditLevel.Security, audit => audit.NoSeals()).Define();
        // Each instance is its own data layer on the same database, as two processes would be. The schema exists before they race.
        var factories = Enumerable.Range(0, Instances).Select(_ => Factory(definition)).ToList();
        try
        {
            using (var first = factories[0].CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(tenants[0])))
                Assert.Empty(first.Query<SpoRole>().ToList());
            var services = factories.Select(f => SpoSecurity.Create(definition, f)).ToList();

            foreach (var tenant in tenants)
                await Task.WhenAll(services.Select(async s =>
                {
                    await Task.Yield();
                    await s.SeedRolesAsync(tenant);
                }));

            foreach (var tenant in tenants)
            {
                using var space = factories[0].CreateSystemObjectSpace("test", SpoTenantScope.ForTenant(tenant));
                var roles = space.Query<SpoRole>().ToList();
                Assert.Equal(["Sales.Admin", "Sales.Manager", "Sales.User", "Support.Agent"], roles.Select(r => r.Name).Order(StringComparer.Ordinal));
                Assert.All(roles, r => Assert.True(r.IsCodeDefined));
                Assert.Equal(3, space.Query<SpoRoleImplies>().Count());
                Assert.Single(space.Query<SpoSecurityVersion>().ToList());
                Assert.Single(await space.Audit.Query().ToListAsync(), entry => entry.Kind == SpoAuditKind.SecuritySeed);
            }
        }
        finally
        {
            foreach (var factory in factories)
                factory.Dispose();
        }
    }
}
