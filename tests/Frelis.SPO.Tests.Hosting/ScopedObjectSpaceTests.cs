using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>One ObjectSpace per scope, keyed layers, the scope's context and token, disposal by the container (card P1.F9.3b).</summary>
public sealed class ScopedObjectSpaceTests
{
    private static ServiceProvider Services(TempDatabase db, Action<SpoHostingOptions>? configure = null, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddSpo(HostingModel.Definition(), o =>
        {
            (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString);
            configure?.Invoke(o);
        });
        more?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static int Notes(ServiceProvider provider)
    {
        using var space = provider.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();
        return space.Query<HsNote>().Count();
    }

    [Fact]
    public void OneObjectSpacePerScopeTheSameWithinAScope()
    {
        using var db = new TempDatabase();
        using var provider = Services(db);

        ISpoObjectSpace first;
        using (var scope = provider.CreateScope())
        {
            first = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            Assert.Same(first, scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>());
        }
        using (var scope = provider.CreateScope())
            Assert.NotSame(first, scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>());

        // Disposed with its scope.
        Assert.Throws<ObjectDisposedException>(() => first.Query<HsNote>().Count());
    }

    [Fact]
    public async Task AnAsyncScopeDisposesTheObjectSpaceAndNothingIsCommitted()
    {
        using var db = new TempDatabase();
        await using var provider = Services(db);
        ISpoObjectSpace space;

        await using (var scope = provider.CreateAsyncScope())
        {
            space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            space.CreateObject<HsNote>().Text = "committed";
            await space.CommitChangesAsync();
            space.CreateObject<HsNote>().Text = "left";
        }

        await Assert.ThrowsAsync<ObjectDisposedException>(() => space.Query<HsNote>().ToListAsync());
        Assert.Equal(1, Notes(provider));
    }

    [Fact]
    public void UnsavedChangesAtScopeEndAreOneWarningWithCountsAndClassesOnly()
    {
        using var db = new TempDatabase();
        var capture = new LogCapture();
        using var provider = Services(db, more: s => s.AddLogging(l => l.AddProvider(capture)));

        using (var scope = provider.CreateScope())
        {
            var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
            space.CreateObject<HsNote>().Text = "MARKER-VALUE-1";
            space.CreateObject<HsNote>().Text = "MARKER-VALUE-2";
        }

        var warning = Assert.Single(capture.Lines, l => l.Level == LogLevel.Warning);
        Assert.Equal((int)SpoTraceEvent.ChangesDiscarded, warning.Id.Id);
        Assert.Equal("Frelis.SPO.Diagnostics", warning.Category);
        Assert.Contains("2", warning.Text, StringComparison.Ordinal);
        Assert.Contains(nameof(HsNote), warning.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(capture.Lines, l => l.Text.Contains("MARKER-VALUE", StringComparison.Ordinal));
        Assert.Equal(0, Notes(provider));
    }

    [Fact]
    public void AKeyedLayerResolvesAndOnlyTheDefaultIsInTheEnumeration()
    {
        using var db = new TempDatabase();
        using var archive = new TempDatabase();
        var definition = HostingModel.Definition();
        var tags = new SpoModelBuilder().AddModule<HostingTagModule>().Define();
        using var provider = new ServiceCollection()
            .AddSpo(definition, o => (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString))
            .AddSpo("archive", tags, o => (o.Database, o.ConnectionString) = ("sqlite", archive.ConnectionString))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.Same(definition, provider.GetRequiredService<SpoModelDefinition>());
        Assert.Same(tags, provider.GetRequiredKeyedService<SpoModelDefinition>("archive"));
        using var scope = provider.CreateScope();
        var main = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var keyed = scope.ServiceProvider.GetRequiredKeyedService<ISpoObjectSpace>("archive");

        Assert.NotSame(main, keyed);
        Assert.Same(keyed, scope.ServiceProvider.GetRequiredKeyedService<ISpoObjectSpace>("archive"));
        keyed.CreateObject<HsTag>().Name = "kept";
        keyed.CommitChanges();
        Assert.Equal(1, keyed.Query<HsTag>().Count());
        Assert.Same(main, Assert.Single(scope.ServiceProvider.GetServices<ISpoObjectSpace>()));
    }

    [Fact]
    public void TheSystemObjectSpaceIsNeverAService()
    {
        using var db = new TempDatabase();
        var services = new ServiceCollection().AddSpo(HostingModel.Definition(), o => (o.Database, o.ConnectionString) = ("sqlite", db.ConnectionString));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        // Every ObjectSpace the container registers is the user one of its layer.
        Assert.All(services.Where(d => d.ServiceType == typeof(ISpoObjectSpace)), d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));
        Assert.False(((SpoObjectSpace)scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>()).IsSystem);
        Assert.Null(scope.ServiceProvider.GetKeyedService<ISpoObjectSpace>("system"));
    }

    [Fact]
    public void TheScopeContextReachesTheObjectSpace()
    {
        using var db = new TempDatabase();
        using var provider = Services(db, o => o.UseScopeContext(sp => sp.GetRequiredService<SpoExecutionContext>()),
            s => s.AddScoped(_ => SpoExecutionContext.Create(b => b.UserId = "user-7")));

        using var scope = provider.CreateScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();

        Assert.Equal("user-7", space.Context.UserId);
        Assert.Same(scope.ServiceProvider.GetRequiredService<SpoExecutionContext>(), space.Context);
    }

    [Fact]
    public async Task ACancelledScopeTokenCancelsAQueryAndACommit()
    {
        using var db = new TempDatabase();
        using var cancel = new CancellationTokenSource();
        using var provider = Services(db, o => o.UseScopeCancellation(_ => cancel.Token));
        await using var scope = provider.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        space.CreateObject<HsNote>().Text = "pending";

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.Query<HsNote>().ToListAsync());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync());
        Assert.Single(space.ModifiedObjects); // a cancelled call leaves the changes pending
        Assert.Equal(0, Notes(provider));
    }

    [Fact]
    public async Task TwoConcurrentCallsOnTheScopedObjectSpaceAreConcurrentUse()
    {
        using var db = new TempDatabase();
        using var provider = Services(db);
        await using var scope = provider.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Started before the block, so it does not share the block's flow.
        var other = Task.Run(async () =>
        {
            await go.Task;
            return await Record.ExceptionAsync(() => space.Query<HsNote>().ToListAsync());
        });

        await space.ExecuteInTransactionAsync(async _ =>
        {
            go.SetResult();
            var error = await other;
            Assert.Equal(SpoObjectSpaceException.ConcurrentUse, Assert.IsType<SpoObjectSpaceException>(error).Code);
        });
    }
}
