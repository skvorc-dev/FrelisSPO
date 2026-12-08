using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum ScState
{
    Open = 1,
    Done = 2,
}

/// <summary>What the server hook of <see cref="ScItem"/> does in the running test.</summary>
public static class ScScript
{
    private static readonly AsyncLocal<Action<ScItem, SpoSavingContext>?> Current = new();

    public static Action<ScItem, SpoSavingContext>? Server
    {
        get => Current.Value;
        set => Current.Value = value;
    }

    private static readonly AsyncLocal<Action<ScItem>?> SavedHook = new();
    private static readonly AsyncLocal<int[]?> Built = new();

    /// <summary>Called by <c>OnSaved</c>.</summary>
    public static Action<ScItem>? Saved
    {
        get => SavedHook.Value;
        set => SavedHook.Value = value;
    }

    /// <summary>How many times <c>AfterConstruction</c> ran; a one-element array so the count survives the async flow.</summary>
    public static int[] Constructed => Built.Value ??= [0];

    public static void Reset() => (Server, Saved, Built.Value) = (null, null, [0]);
}

[SpoEntity("3d5b6a10-7e2c-4f81-9a64-c0b1d2e3f501")]
public partial class ScItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(3), SpoPrecision(18, 4)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(4)] public ScState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(5)] public DateTime? Seen { get => field; set => SetPropertyValue(nameof(Seen), ref field, value); }
    [SpoField(6), SpoMaxLength(40)] public string Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); } = "";

    protected override void OnSavingServer(SpoSavingContext save) => ScScript.Server?.Invoke(this, save);

    protected override void OnSaved() => ScScript.Saved?.Invoke(this);

    protected override void AfterConstruction() => ScScript.Constructed[0]++;
}

public sealed class ServerChangeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ScItem.SpoMetadata];
}

/// <summary>Capturing what the server side of a commit changed (card P1.F11.2a, D-80).</summary>
public abstract class ServerChangeCaptureTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Sink : ISpoServerChangeSink
    {
        public List<SpoServerChanges> Received { get; } = [];

        public void ServerChanged(SpoServerChanges changes) => Received.Add(changes);
    }

    private sealed class HideHidden : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == ScItem.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<ScItem>(x => !x.Name.StartsWith("hidden", StringComparison.Ordinal))
                : null;
    }

    private sealed class NoSecret : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == "Secret" ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private static readonly DateTime Moment = new(2026, 11, 20, 10, 30, 0, DateTimeKind.Utc);

    private SpoModel Model(Sink? sink, bool guarded = false)
    {
        ScScript.Server = null;
        var builder = new SpoModelBuilder().AddModule<ServerChangeModule>();
        if (sink is not null)
            builder.UseServerChangeSink(sink);
        if (guarded)
            builder.UseQueryFilter(new HideHidden()).UseFieldAccess(new NoSecret());
        return builder.Build(NewProvider());
    }

    private static string NameOf(int field) => ScItem.SpoMetadata.Properties.Single(p => p.Number == field).ClrName;

    private static string[] Names(SpoServerChangeEntry entry) => [.. entry.Fields.Select(f => NameOf(f.Field)).Order(StringComparer.Ordinal)];

    private static object? Value(SpoServerChangeEntry entry, string name) => entry.Fields.Single(f => NameOf(f.Field) == name).Value;

    [ConformanceFact]
    public void AHookANumberAndTheStampsAreListedWithTypedValuesAndTheVersion()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var sink = new Sink();
        var model = Model(sink);
        using var space = Open(model);
        ScScript.Server = (item, _) => (item.Total, item.State, item.Seen) = (12.5m, ScState.Done, Moment);
        var item = space.CreateObject<ScItem>();
        item.Name = "client";

        space.CommitChanges();

        var changes = Assert.Single(sink.Received);
        var entry = Assert.Single(changes.Entries);
        Assert.Equal(SpoServerChangeOperation.Inserted, entry.Operation);
        Assert.Equal(ScItem.SpoMetadata.Id.Value, entry.EntityId);
        Assert.Equal(SpoKeyValue.FromGuid(item.Id), entry.Key);
        Assert.Equal(item.Version, entry.Version);
        Assert.Equal(0, entry.Position);
        // What the client set (Name) is not listed; the number, the hook's values and the stamps are.
        Assert.Contains("Number", Names(entry));
        Assert.Contains("Total", Names(entry));
        Assert.Contains("State", Names(entry));
        Assert.Contains("Seen", Names(entry));
        Assert.Contains("CreatedAt", Names(entry));
        Assert.Contains("ModifiedAt", Names(entry));
        Assert.DoesNotContain("Name", Names(entry));
        Assert.DoesNotContain("Secret", Names(entry));
        Assert.DoesNotContain("Version", Names(entry));
        Assert.Equal(12.5m, Assert.IsType<decimal>(Value(entry, "Total")));
        Assert.Equal(2, Convert.ToInt64(Value(entry, "State"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.IsNotType<ScState>(Value(entry, "State")); // the stored integer, not the enum
        var seen = Assert.IsType<DateTime>(Value(entry, "Seen"));
        Assert.Equal(DateTimeKind.Utc, seen.Kind);
        Assert.Equal(Moment, seen);
        Assert.Equal(1L, Convert.ToInt64(Value(entry, "Number"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AHookThatSetsTheCurrentValueListsNoFieldForIt()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var sink = new Sink();
        var model = Model(sink);
        using var space = Open(model);
        var item = space.CreateObject<ScItem>();
        (item.Name, item.State) = ("a", ScState.Done);
        space.CommitChanges();
        sink.Received.Clear();

        item.Name = "b";
        ScScript.Server = (i, _) =>
        {
            i.State = ScState.Done; // equal to the current value
            i.Total = 3m;
        };
        space.CommitChanges();

        var entry = Assert.Single(Assert.Single(sink.Received).Entries);
        Assert.Equal(SpoServerChangeOperation.Updated, entry.Operation);
        Assert.Contains("Total", Names(entry));
        Assert.DoesNotContain("State", Names(entry));
        Assert.DoesNotContain("Name", Names(entry));
        Assert.Equal(2L, entry.Version);
    }

    [ConformanceFact]
    public void ARowTheContextMayNotReadAndAFieldItMayNotReadAreLeftOut()
    {
        var sink = new Sink();
        var model = Model(sink, guarded: true);
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));
        ScScript.Server = (item, _) => item.Secret = "s";
        space.CreateObject<ScItem>().Name = "client";
        space.CreateObject<ScItem>().Name = "hidden by client";
        space.CreateObject<ScItem>().Name = "hidden too";

        space.CommitChanges();

        // Three objects were saved, but the context may read one of them only; nothing says a second or a third existed.
        var entry = Assert.Single(Assert.Single(sink.Received).Entries);
        Assert.DoesNotContain("Secret", Names(entry));
        Assert.NotNull(entry.Version);
        Assert.Contains("Number", Names(entry));
    }

    [ConformanceFact]
    public void TwoInnerCommitsAndANormalEndHandOverOneSetAndARollbackHandsOverNothing()
    {
        var sink = new Sink();
        var model = Model(sink);
        using var space = Open(model);

        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<ScItem>().Name = "one";
            space.CommitChanges();
            space.CreateObject<ScItem>().Name = "two";
            space.CommitChanges();
            Assert.Empty(sink.Received); // not inside the block
        });

        var set = Assert.Single(sink.Received);
        Assert.Equal(2, set.Entries.Count);
        Assert.Equal([0, 1], set.Entries.Select(e => e.Position));

        sink.Received.Clear();
        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<ScItem>().Name = "three";
            space.CommitChanges();
            throw new InvalidOperationException("roll back");
        }));
        Assert.Empty(sink.Received);
    }

    [ConformanceFact]
    public void WithoutASinkNoObjectGetsAMask()
    {
        var model = Model(null);
        using var space = Open(model);
        var seen = new List<bool>();
        ScScript.Server = (item, _) => seen.Add(item.SpoHasServerCapture);
        space.CreateObject<ScItem>().Name = "a";
        space.CommitChanges();
        Assert.Equal([false], seen);

        var withSink = Model(new Sink());
        using var other = Open(withSink);
        ScScript.Server = (item, _) => seen.Add(item.SpoHasServerCapture);
        other.CreateObject<ScItem>().Name = "b";
        other.CommitChanges();
        Assert.Equal([false, true], seen);
    }

    [ConformanceFact]
    public void AFailedCommitHandsOverNothingAndEndsTheCapture()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var sink = new Sink();
        var model = Model(sink);
        using var space = Open(model);
        var item = space.CreateObject<ScItem>();
        item.Name = "a";
        ScScript.Server = (_, _) => throw new InvalidOperationException("hook failed");

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        Assert.Empty(sink.Received);
        Assert.False(item.SpoHasServerCapture);
    }
}
