using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public static class HsScript
{
    private static readonly AsyncLocal<List<string>?> Current = new();

    /// <summary>What the hooks of the running test did, in order; created in the test's own flow.</summary>
    public static List<string> Trace => Current.Value ??= [];
}

// One hook of each side; the names say where each should run.
[SpoEntity("5b0d8c1e-7a43-4e2f-9d16-3c4a5b6c7d01")]
public partial class HsSided : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    protected override void AfterConstruction() => HsScript.Trace.Add("AfterConstruction");

    [SpoHook(SpoHookSide.Client)]
    protected override void OnChanging(string propertyName, object? oldValue, object? newValue) => HsScript.Trace.Add("OnChanging.Client");

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) => HsScript.Trace.Add("OnChanged.Both");

    [SpoHook(SpoHookSide.Client)]
    protected override void OnSaving(SpoSavingContext save) => HsScript.Trace.Add("OnSaving.Client");

    // Declared without an attribute: a hook runs on both sides.
    protected override void OnSaved() => HsScript.Trace.Add("OnSaved.Both");

    // A server-saving hook never runs on a client, whatever side it was marked with.
    [SpoHook(SpoHookSide.Client)]
    protected override void OnSavingServer(SpoSavingContext save) => HsScript.Trace.Add("OnSavingServer");
}

// Only the async form of OnSaved, on the server: a sync client commit must not be refused for it (SPO1082).
[SpoEntity("5b0d8c1e-7a43-4e2f-9d16-3c4a5b6c7d02")]
public partial class HsServerAsync : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoHook(SpoHookSide.Server)]
#pragma warning disable SPO0044 // the point of the test: an async-only hook that runs on the server alone
    protected override ValueTask OnSavedAsync()
#pragma warning restore SPO0044
    {
        HsScript.Trace.Add("OnSavedAsync.Server");
        return ValueTask.CompletedTask;
    }
}

// A sync form for the client and an async form for the server: an async client commit calls the sync one.
[SpoEntity("5b0d8c1e-7a43-4e2f-9d16-3c4a5b6c7d03")]
public partial class HsForms : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoHook(SpoHookSide.Client)]
    protected override void OnSaving(SpoSavingContext save) => HsScript.Trace.Add("OnSaving.Client");

    [SpoHook(SpoHookSide.Server)]
    protected override ValueTask OnSavingAsync(SpoSavingContext save)
    {
        HsScript.Trace.Add("OnSavingAsync.Server");
        return ValueTask.CompletedTask;
    }
}

public sealed class HookSideModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HsSided.SpoMetadata, HsServerAsync.SpoMetadata, HsForms.SpoMetadata];
}

/// <summary>
/// Hook sides (D-78, card P1.F26.1): a local ObjectSpace runs every hook, a remote client the hooks of the Client and Both sides, a server the
/// hooks of the Server and Both sides. A local ObjectSpace with <c>RunningSide</c> set stands in for a remote one here: the commit path is the
/// same, only the hooks are filtered.
/// </summary>
public abstract class HookSideTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel? _model;

    private static List<string> Trace => HsScript.Trace;

    private SpoModel Model => _model ??= new SpoModelBuilder().AddModule<HookSideModule>().Build(NewProvider());

    private ISpoObjectSpace Open(SpoHookSide side)
    {
        _ = Trace; // created in the test's own flow: a commit runs as an async method even when it is called sync
        var space = Db.OpenObjectSpace(Model);
        ((SpoObjectSpace)space).RunningSide = side;
        return space;
    }

    private static HsSided Make(ISpoObjectSpace space)
    {
        var item = space.CreateObject<HsSided>();
        item.Name = "a";
        return item;
    }

    [ConformanceFact]
    public void ALocalObjectSpaceRunsEveryHook()
    {
        using var space = Open(SpoHookSide.Both);
        _ = Make(space);
        space.CommitChanges();
        Assert.Equal(
            ["AfterConstruction", "OnChanging.Client", "OnChanged.Both", "OnSaving.Client", "OnSavingServer", "OnSaved.Both"], Trace);
    }

    [ConformanceFact]
    public void AClientRunsItsOwnAndSharedHooksOnly()
    {
        using var space = Open(SpoHookSide.Client);
        _ = Make(space);
        space.CommitChanges();
        // OnSavingServer is marked Client and still does not run: it needs the data.
        Assert.Equal(["AfterConstruction", "OnChanging.Client", "OnChanged.Both", "OnSaving.Client", "OnSaved.Both"], Trace);
    }

    [ConformanceFact]
    public void AServerRunsItsOwnAndSharedHooksOnly()
    {
        using var space = Open(SpoHookSide.Server);
        _ = Make(space);
        space.CommitChanges();
        // The life-cycle hook and the shared ones run; the Client hooks and the setter hook marked Client do not.
        Assert.Equal(["AfterConstruction", "OnChanged.Both", "OnSavingServer", "OnSaved.Both"], Trace);
    }

    [ConformanceFact]
    public void ASyncClientCommitIsNotRefusedForAnAsyncHookThatRunsOnTheServerOnly()
    {
        using var space = Open(SpoHookSide.Client);
        var item = space.CreateObject<HsServerAsync>();
        item.Name = "a";
        space.CommitChanges();
        Assert.DoesNotContain("OnSavedAsync.Server", Trace);
    }

    [ConformanceFact]
    public async Task AnAsyncClientCommitCallsTheSyncFormWhenOnlyThatFormRunsThere()
    {
        using var space = Open(SpoHookSide.Client);
        var item = space.CreateObject<HsForms>();
        item.Name = "a";
        await space.CommitChangesAsync();
        Assert.Equal(["OnSaving.Client"], Trace);
    }

    [ConformanceFact]
    public async Task AnAsyncServerCommitCallsTheAsyncFormOnly()
    {
        using var space = Open(SpoHookSide.Server);
        var item = space.CreateObject<HsForms>();
        item.Name = "a";
        await space.CommitChangesAsync();
        Assert.Equal(["OnSavingAsync.Server"], Trace);
    }
}
