using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

public static class RmTrace
{
    private static readonly AsyncLocal<List<string>?> Current = new();

    public static List<string> Now => Current.Value ??= [];
}

/// <summary>An entity with a hook of every side.</summary>
[SpoEntity("6c1e9d2f-8b54-4f30-a627-4d5b6c7d8e01")]
public partial class RmItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    protected override void AfterConstruction() => RmTrace.Now.Add("AfterConstruction");

    [SpoHook(SpoHookSide.Client)]
    protected override void OnChanging(string propertyName, object? oldValue, object? newValue) => RmTrace.Now.Add("OnChanging.Client");

    [SpoHook(SpoHookSide.Server)]
    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) => RmTrace.Now.Add("OnChanged.Server");
}

public sealed class RmModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RmItem.SpoMetadata];
}

/// <summary>The seam double: answers the session and records every other call.</summary>
internal sealed class RecordingRemote(SpoRemoteSession session) : ISpoRemoteOperations
{
    public ValueTask<SpoRemoteUploadAnswer> UploadAsync(bool async, SpoRemoteUploadRequest request, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<Stream> OpenFileAsync(bool async, SpoRemoteFileRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public List<string> Calls { get; } = [];

    public ValueTask<SpoRemoteSession> OpenAsync(bool async, SpoRemoteSessionRequest request, CancellationToken cancellationToken)
    {
        Calls.Add("session");
        return ValueTask.FromResult(session);
    }

    public ValueTask<SpoRemoteRows> ReadAsync(bool async, SpoRemoteRead read, CancellationToken cancellationToken)
    {
        Calls.Add("read");
        throw new InvalidOperationException("read");
    }

    public ValueTask<object?> ScalarAsync(bool async, SpoRemoteQuery query, CancellationToken cancellationToken)
    {
        Calls.Add("scalar");
        throw new InvalidOperationException("scalar");
    }

    public ValueTask<SpoRemoteCommitAnswer> CommitAsync(bool async, SpoChangeSet changes, CancellationToken cancellationToken)
    {
        Calls.Add("commit");
        throw new InvalidOperationException("commit");
    }

    public ValueTask<SpoRemoteOutcome> OutcomeAsync(bool async, Guid requestId, CancellationToken cancellationToken)
    {
        Calls.Add("outcome");
        throw new InvalidOperationException("outcome");
    }
}

internal static class RemoteTestKit
{
    public static readonly SpoRemoteLimits Limits = new()
    {
        MaxBodyBytes = 1 << 20, MaxChangeSetEntries = 1000, MaxFilterDepth = 16, MaxFilterNodes = 256, MaxInItems = 500, MaxChangeSetFields = 512, MaxFilterLiteralLength = 1024,
        MaxPageSize = 1000, MaxIncludeDepth = 4, TimeoutSeconds = 30,
    };

    public static SpoRemoteSession Session(Guid? tenant = null, IReadOnlyList<Guid>? companies = null, IReadOnlyList<Guid>? allowed = null) => new()
    {
        UserId = "user-1",
        Roles = ["clerk"],
        TenantId = tenant,
        AllowedCompanyIds = allowed ?? companies ?? [],
        CompanyIds = companies ?? [],
        Limits = Limits,
    };

    public static SpoModel ClientModel(bool tenant = false, bool company = false)
    {
        var builder = new SpoModelBuilder().AddModule<RmModule>();
        if (tenant)
            builder.UseTenantMode();
        if (company)
            builder.UseCompanyMode();
        return builder.Define().BindRemote();
    }

    public static (SpoObjectSpace Space, RecordingRemote Remote) Open(SpoModel? model = null, SpoRemoteSession? session = null, bool async = true,
        IReadOnlyList<Guid>? companies = null, SpoObjectSpaceOptions? options = null, bool asyncOnlyHost = false)
    {
        var remote = new RecordingRemote(session ?? Session());
        var space = SpoObjectSpace.OpenRemoteAsync(async, model ?? ClientModel(), remote, companies ?? [], options, asyncOnlyHost, default)
            .AsTask().GetAwaiter().GetResult();
        return (space, remote);
    }
}

public sealed class RemoteModelTests
{
    [Fact]
    public void AClientModelBindsWithEveryModeAndHasNoDatabase()
    {
        var model = new SpoModelBuilder().AddModule<RmModule>().UseTenantMode().UseCompanyMode().Define().BindRemote();
        Assert.True(model.IsRemote);
        Assert.Null(model.Dialect);
    }

    [Fact]
    public void AClientModelHasTheFingerprintOfItsEntities() =>
        Assert.Equal(SpoModelFingerprint.Compute(RmModule_Entities), SpoModelFingerprint.Of(RemoteTestKit.ClientModel()));

    private static IReadOnlyCollection<EntityMetadata> RmModule_Entities => [RmItem.SpoMetadata];

    [Fact]
    public void AClientModelOpensNoDatabaseAndChecksNoSchema()
    {
        var model = RemoteTestKit.ClientModel();
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.OpenObjectSpace()).Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.OpenObjectSpace("x")).Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.OpenObjectSpace(new SpoObjectSpaceOptions())).Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.ApplyMigrations()).Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.ApplyMigrations("x")).Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.GetMigrationStatus()).Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.Adopt()).Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Assert.Throws<SpoObjectSpaceException>(() => model.ExportSchemaSnapshot()).Code);
    }

    [Fact]
    public async Task AClientModelOpensNoDatabaseAsyncEither()
    {
        var model = RemoteTestKit.ClientModel();
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => model.ApplyMigrationsAsync())).Code);
    }

    [Fact]
    public void TheProviderStubOpensNothing()
    {
        Assert.Throws<SpoObjectSpaceException>(() => SpoRemoteProvider.Instance.Open());
        Assert.Throws<SpoObjectSpaceException>(() => SpoRemoteProvider.Instance.Open("x"));
        Assert.Throws<SpoObjectSpaceException>(() => SpoRemoteProvider.Instance.OpenAsync(default));
    }
}

public sealed class RemoteSessionTests
{
    [Fact]
    public void OpeningAsksTheServerOnceAndBuildsTheContextFromTheAnswer()
    {
        var tenant = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var session = RemoteTestKit.Session(tenant, [company], [company, other]);
        var (space, remote) = RemoteTestKit.Open(RemoteTestKit.ClientModel(tenant: true, company: true), session, async: false, companies: [company]);
        Assert.Equal(["session"], remote.Calls);
        Assert.Equal("user-1", space.Context.UserId);
        Assert.Equal(tenant, space.Context.TenantId);
        Assert.Equal(company, space.Context.CurrentCompanyId);
        Assert.Equal([company], space.Context.ActiveCompanyIds);
        Assert.Contains("clerk", space.Context.Roles);
        Assert.Same(space.Context, space.Context);
        Assert.True(space.IsRemote);
        Assert.Equal(SpoHookSide.Client, space.RunningSide);
        Assert.Equal(tenant, ((ISpoObjectSpace)space).GetTenantOf(space.CreateObject<RmItem>()));
        space.Dispose();
        Assert.Equal(["session"], remote.Calls);
    }

    [Fact]
    public async Task AsyncOpeningAsksOnceToo()
    {
        var remote = new RecordingRemote(RemoteTestKit.Session());
        await using var space = await SpoObjectSpace.OpenRemoteAsync(true, RemoteTestKit.ClientModel(), remote, [], null, false, default);
        Assert.Equal(["session"], remote.Calls);
    }

    [Fact]
    public void ATenantModelWithoutATenantInTheAnswerIsRefused() =>
        Assert.Equal(SpoExecutionContextException.TenantMissingCode,
            Assert.Throws<SpoExecutionContextException>(() => RemoteTestKit.Open(RemoteTestKit.ClientModel(tenant: true))).Code);

    [Fact]
    public void ATenantInTheAnswerOfANonTenantModelIsRefused() =>
        Assert.Throws<SpoWireException>(() => RemoteTestKit.Open(session: RemoteTestKit.Session(Guid.CreateVersion7())));

    [Fact]
    public void ACompanyModelWithAnEmptySelectionIsRefused() =>
        Assert.Equal(SpoExecutionContextException.CurrentCompanyMissingCode,
            Assert.Throws<SpoExecutionContextException>(() => RemoteTestKit.Open(RemoteTestKit.ClientModel(company: true), RemoteTestKit.Session())).Code);

    [Fact]
    public void ACompanyOutsideTheAllowedListIsRefused()
    {
        var company = Guid.CreateVersion7();
        var session = RemoteTestKit.Session(null, [company], [Guid.CreateVersion7()]);
        Assert.Throws<SpoWireException>(() => RemoteTestKit.Open(RemoteTestKit.ClientModel(company: true), session, companies: [company]));
    }

    [Fact]
    public void ASelectionTheAnswerDoesNotEchoIsRefused()
    {
        var asked = Guid.CreateVersion7();
        var session = RemoteTestKit.Session(null, [Guid.CreateVersion7()]);
        Assert.Throws<SpoWireException>(() => RemoteTestKit.Open(RemoteTestKit.ClientModel(company: true), session, companies: [asked]));
    }

    [Fact]
    public void AnAnswerWithoutAUserIdIsRefused() =>
        Assert.Throws<SpoWireException>(() => RemoteTestKit.Open(session: RemoteTestKit.Session() with { UserId = " " }));

    [Fact]
    public void AClientNeverChoosesItsContext()
    {
        var options = new SpoObjectSpaceOptions { Context = SpoExecutionContext.Empty };
        var remote = new RecordingRemote(RemoteTestKit.Session());
        var failure = Assert.Throws<SpoObjectSpaceException>(() => SpoObjectSpace.OpenRemoteAsync(true, RemoteTestKit.ClientModel(), remote, [], options, false, default)
            .AsTask().GetAwaiter().GetResult());
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, failure.Code);
        Assert.Empty(remote.Calls);
    }

    [Fact]
    public void ASyncOpenOnAnAsyncOnlyHostIsRefusedBeforeACall()
    {
        var remote = new RecordingRemote(RemoteTestKit.Session());
        var failure = Assert.Throws<SpoObjectSpaceException>(() => SpoObjectSpace.OpenRemoteAsync(false, RemoteTestKit.ClientModel(), remote, [], null, true, default)
            .AsTask().GetAwaiter().GetResult());
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, failure.Code);
        Assert.Empty(remote.Calls);
    }

    [Fact]
    public void ASyncCallOnAnAsyncOnlyHostIsRefusedAfterOpeningAsync()
    {
        var (space, remote) = RemoteTestKit.Open(asyncOnlyHost: true);
        var failure = Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<RmItem>(Guid.CreateVersion7()));
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, failure.Code);
        Assert.Equal(["session"], remote.Calls);
    }
}

public sealed class RemoteHookSideTests
{
    [Fact]
    public void AClientRunsItsOwnSetterHooksAndTheLifeCycleOnes()
    {
        var (space, _) = RemoteTestKit.Open();
        RmTrace.Now.Clear();
        var item = space.CreateObject<RmItem>();
        item.Name = "a";
        Assert.Equal(["AfterConstruction", "OnChanging.Client"], RmTrace.Now);
    }

    [Fact]
    public void AServerRunsItsOwnSetterHooksOnly()
    {
        var (space, _) = RemoteTestKit.Open();
        space.RunningSide = SpoHookSide.Server;
        RmTrace.Now.Clear();
        var item = space.CreateObject<RmItem>();
        item.Name = "a";
        Assert.Equal(["AfterConstruction", "OnChanged.Server"], RmTrace.Now);
    }

    [Fact]
    public void AnObjectOutsideAnyObjectSpaceRunsEveryHook()
    {
        RmTrace.Now.Clear();
#pragma warning disable SPO0047 // the point of the test: an object that belongs to no ObjectSpace
        var item = new RmItem { Name = "a" };
#pragma warning restore SPO0047
        Assert.Contains("OnChanging.Client", RmTrace.Now);
        Assert.Contains("OnChanged.Server", RmTrace.Now);
        Assert.NotNull(item);
    }
}
