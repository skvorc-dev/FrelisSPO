using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

public sealed class HookContextTests
{
    private static readonly PropertyMetadata[] Properties =
    [
        new(1, nameof(TrackedNote.Title), typeof(string), true, getValue: o => ((TrackedNote)o).Title),
        new(2, nameof(TrackedNote.Amount), typeof(decimal), false, getValue: o => ((TrackedNote)o).Amount),
        new(3, nameof(TrackedNote.Count), typeof(int), false, getValue: o => ((TrackedNote)o).Count),
        new(4, nameof(TrackedNote.Memo), typeof(string), true, getValue: o => ((TrackedNote)o).Memo),
        new(5, "Computed", typeof(int), false),
    ];

    private static readonly int[] Slots = [.. Properties.Select(p => TrackedNote.Slot(p.ClrName))];

    private static readonly ISpoObjectSpace Space = DispatchProxy.Create<ISpoObjectSpace, NoObjectSpace>();

    private static TrackedNote Loaded(string title = "a", decimal amount = 1m, int count = 2)
    {
        var note = new TrackedNote();
        note.SpoBeginLoading();
        note.Title = title;
        note.Amount = amount;
        note.Count = count;
        note.SpoEndLoading();
        return note;
    }

    private static SpoSavingContext Saving(TrackedNote note, bool isNew = false)
    {
        var context = new SpoSavingContext(Space, SpoExecutionContext.Empty, CancellationToken.None);
        context.Reset(note, isNew, Properties, Slots);
        return context;
    }

    private static List<string> Changed(SpoSavingContext context)
    {
        var names = new List<string>();
        foreach (var name in context.ChangedProperties)
            names.Add(name);
        return names;
    }

    [Fact]
    public void ChangedPropertiesEnumeratesExactlyTheChangedProperties()
    {
        var note = Loaded();
        note.Count = 5;
        note.Memo = "m";
        note.Amount = 1m; // equal value: no change

        Assert.Equal([nameof(TrackedNote.Count), nameof(TrackedNote.Memo)], Changed(Saving(note)));
    }

    [Fact]
    public void ChangedPropertiesIsEmptyForAnUnchangedObject()
    {
        var context = Saving(Loaded());
        Assert.Empty(Changed(context));
        Assert.False(context.HasChanges);
    }

    [Fact]
    public void ChangedPropertiesAllocatesNothingPerItem()
    {
        var note = Loaded();
        note.Title = "b";
        note.Amount = 9m;
        note.Count = 7;
        var context = Saving(note);
        var count = 0;
        void Enumerate()
        {
            foreach (var name in context.ChangedProperties)
                count += name.Length;
        }

        Enumerate(); // JIT outside the measurement
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            Enumerate();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(count > 0);
    }

    [Fact]
    public void OriginalReturnsTheValueBeforeTheFirstChange()
    {
        var note = Loaded(title: "first", amount: 3m);
        note.Title = "second";
        note.Title = "third";
        note.Amount = 4m;
        var context = Saving(note);

        Assert.Equal("first", context.Original<string?>(nameof(TrackedNote.Title)));
        Assert.Equal(3m, context.Original<decimal>(nameof(TrackedNote.Amount)));
        Assert.True(context.HasChanges);
    }

    [Fact]
    public void OriginalOfAnUnchangedPropertyIsItsCurrentValue()
    {
        var context = Saving(Loaded(count: 42));
        Assert.Equal(42, context.Original<int>(nameof(TrackedNote.Count)));
        Assert.Null(context.Original<string?>(nameof(TrackedNote.Memo)));
    }

    [Fact]
    public void OriginalOfAnUnknownPropertyThrows()
    {
        var ex = Assert.Throws<ArgumentException>(() => Saving(Loaded()).Original<int>("Nope"));
        Assert.Equal("propertyName", ex.ParamName);
    }

    [Fact]
    public void RejectCollectsCodeAndMessagePerObject()
    {
        var first = Loaded();
        var second = Loaded();
        var context = Saving(first);
        context.Reject("ORDER-01", "Amount must be positive.");
        context.Reset(second, isNew: true, Properties, Slots);
        context.Reject("ORDER-02", "Customer is missing.");

        Assert.True(context.IsNew);
        Assert.Collection(context.Rejections,
            r => Assert.Equal((first, "ORDER-01", "Amount must be positive."), (r.Entity as TrackedNote, r.Code, r.Message)),
            r => Assert.Equal((second, "ORDER-02", "Customer is missing."), (r.Entity as TrackedNote, r.Code, r.Message)));

        context.ClearRejections();
        Assert.Empty(context.Rejections);
    }

    [Theory]
    [InlineData(null, "message")]
    [InlineData(" ", "message")]
    [InlineData("CODE", "")]
    public void RejectNeedsCodeAndMessage(string? code, string message) =>
        Assert.ThrowsAny<ArgumentException>(() => Saving(Loaded()).Reject(code!, message));

    [Fact]
    public void SavingContextCarriesSpaceExecutionContextAndToken()
    {
        using var source = new CancellationTokenSource();
        var execution = SpoExecutionContext.Create(b => b.UserId = "u1");
        var context = new SpoSavingContext(Space, execution, source.Token);
        context.Reset(Loaded(), isNew: false, Properties, Slots);

        Assert.Same(Space, context.Space);
        Assert.Same(execution, context.ExecutionContext);
        Assert.Equal(source.Token, context.CancellationToken);
        Assert.False(context.IsNew);
    }

    // ---- P1.F5.7b: Reject with a property ----

    [Fact]
    public void ARejectionCarriesThePropertyItIsAboutAndTheTwoArgumentCallCarriesNone()
    {
        var note = Loaded();
        var saving = Saving(note);
        var deleting = new SpoDeletingContext(Space, SpoExecutionContext.Empty, CancellationToken.None);
        deleting.Reset(note, true);

        saving.Reject("amount.negative", "The amount must not be negative.", nameof(TrackedNote.Amount));
        saving.Reject("whole", "Not like this.");
        saving.Reject("id", "About the key.", nameof(TrackedNote.Id));
        deleting.Reject("in.use", "The title is still used.", nameof(TrackedNote.Title));
        deleting.Reject("whole", "Not now.", null);

        Assert.Equal([nameof(TrackedNote.Amount), null, nameof(TrackedNote.Id)], saving.Rejections.Select(r => r.PropertyName));
        Assert.Equal(["amount.negative", "whole", "id"], saving.Rejections.Select(r => r.Code));
        Assert.Equal([nameof(TrackedNote.Title), null], deleting.Rejections.Select(r => r.PropertyName));
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("title")] // names are case-sensitive
    [InlineData("")]
    public void ARejectionForANameThatIsNotAPersistentPropertyIsAnArgumentError(string name)
    {
        var note = Loaded();
        var saving = Saving(note);
        var deleting = new SpoDeletingContext(Space, SpoExecutionContext.Empty, CancellationToken.None);
        deleting.Reset(note, true);

        var fromSaving = Assert.Throws<ArgumentException>(() => saving.Reject("c", "m", name));
        var fromDeleting = Assert.Throws<ArgumentException>(() => deleting.Reject("c", "m", name));

        Assert.Equal("propertyName", fromSaving.ParamName);
        Assert.Equal("propertyName", fromDeleting.ParamName);
        // A programming error is no business rejection: nothing was collected.
        Assert.Empty(saving.Rejections);
        Assert.Empty(deleting.Rejections);
    }

    [Fact]
    public void DeletingContextCollectsRejectionsAndKnowsSoftDelete()
    {
        var note = Loaded();
        var context = new SpoDeletingContext(Space, SpoExecutionContext.Empty, CancellationToken.None);
        context.Reset(note, isSoftDelete: true);
        context.Reject("IN-USE", "The note is still referenced.");

        Assert.True(context.IsSoftDelete);
        Assert.Same(Space, context.Space);
        var rejection = Assert.Single(context.Rejections);
        Assert.Same(note, rejection.Entity);
        Assert.Equal(("IN-USE", "The note is still referenced."), (rejection.Code, rejection.Message));
    }

    [Fact]
    public async Task AsyncHookDefaultsCallTheSyncForm()
    {
        var hooked = new HookedNote();
        await hooked.RunAsyncDefaults(Saving(Loaded()), new SpoDeletingContext(Space, SpoExecutionContext.Empty, CancellationToken.None));
        Assert.Equal(["OnSaving", "OnSavingServer", "OnSaved", "OnDeleting", "OnDeleted"], hooked.Log);
    }

    private sealed class HookedNote : SPOLiteObject<int>
    {
        public List<string> Log { get; } = [];

        public async Task RunAsyncDefaults(SpoSavingContext save, SpoDeletingContext delete)
        {
            Assert.True(OnSavingAsync(save).IsCompletedSuccessfully);
            await OnSavingAsync(save);
            Log.Clear();
            await OnSavingAsync(save);
            await OnSavingServerAsync(save);
            await OnSavedAsync();
            await OnDeletingAsync(delete);
            await OnDeletedAsync();
        }

        protected override void OnSaving(SpoSavingContext save) => Log.Add("OnSaving");

        protected override void OnSavingServer(SpoSavingContext save) => Log.Add("OnSavingServer");

        protected override void OnSaved() => Log.Add("OnSaved");

        protected override void OnDeleting(SpoDeletingContext delete) => Log.Add("OnDeleting");

        protected override void OnDeleted() => Log.Add("OnDeleted");
    }

    // The contexts only hand the ObjectSpace to hooks; no member is called in these tests.
    public class NoObjectSpace : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new NotSupportedException(targetMethod?.Name);
    }
}
