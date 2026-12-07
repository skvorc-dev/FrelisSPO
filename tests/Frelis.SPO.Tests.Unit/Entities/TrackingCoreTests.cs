using System.ComponentModel;
using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

public sealed class TrackingCoreTests
{
    private static readonly int TitleSlot = TrackedNote.Slot(nameof(TrackedNote.Title));

    private static TrackedNote Loaded(Action<TrackedNote>? load = null)
    {
        var note = new TrackedNote();
        note.SpoBeginLoading();
        note.OwnId = Guid.CreateVersion7();
        load?.Invoke(note);
        note.SpoEndLoading();
        return note;
    }

    private static List<string> Listen(TrackedNote note)
    {
        note.PropertyChanged += (_, e) => note.Log.Add($"PropertyChanged {e.PropertyName}");
        return note.Log;
    }

    // ---- real change only (D-30 edges) ----

    [Fact]
    public void RealChangeReturnsTrueSetsTheBitAndKeepsTheOldValue()
    {
        var note = Loaded(n => n.Title = "a");

        Assert.True(note.SetTitle("b"));

        Assert.Equal("b", note.Title);
        Assert.True(note.SpoIsChanged(TitleSlot));
        Assert.Equal("a", note.SpoOldValue(TitleSlot));
        Assert.True(note.SpoHasChanges);
    }

    [Fact]
    public void EqualValueReturnsFalseAndChangesNothing()
    {
        var note = Loaded(n => n.Title = "a");
        var log = Listen(note);

        Assert.False(note.SetTitle(new string('a', 1))); // equal, another instance

        Assert.False(note.SpoHasChanges);
        Assert.Empty(log);
    }

    [Fact]
    public void DecimalWithAnotherScaleIsNotAChange()
    {
        var note = Loaded(n => n.Amount = 1.5m);

        note.Amount = 1.5m;
        Assert.False(note.SpoHasChanges);

        note.Amount = 1.50m;
        Assert.False(note.SpoIsChanged(TrackedNote.Slot(nameof(TrackedNote.Amount))));
        Assert.False(note.SpoHasChanges);

        note.Amount = 1.51m;
        Assert.True(note.SpoIsChanged(TrackedNote.Slot(nameof(TrackedNote.Amount))));
    }

    [Fact]
    public void NullableDecimalComparesValueAndNull()
    {
        var note = Loaded();
        var slot = TrackedNote.Slot(nameof(TrackedNote.MaybeAmount));

        note.MaybeAmount = null;
        Assert.False(note.SpoIsChanged(slot));

        note.MaybeAmount = 1.5m;
        Assert.True(note.SpoIsChanged(slot));
        Assert.Null(note.SpoOldValue(slot));

        note.SpoAcceptChanges();
        note.MaybeAmount = 1.5m;
        Assert.False(note.SpoIsChanged(slot));
        note.MaybeAmount = 1.50m;
        Assert.False(note.SpoIsChanged(slot));
        note.MaybeAmount = 1.6m;
        Assert.True(note.SpoIsChanged(slot));
    }

    [Fact]
    public void DateTimeComparesTicksAndKind()
    {
        var utc = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        var note = Loaded(n => n.When = utc);
        var slot = TrackedNote.Slot(nameof(TrackedNote.When));

        note.When = new DateTime(utc.Ticks, DateTimeKind.Utc);
        Assert.False(note.SpoIsChanged(slot));

        note.When = new DateTime(utc.Ticks, DateTimeKind.Unspecified);
        Assert.True(note.SpoIsChanged(slot));
    }

    [Fact]
    public void NullableDateTimeComparesTicksKindAndNull()
    {
        var utc = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        var note = Loaded(n => n.MaybeWhen = utc);
        var slot = TrackedNote.Slot(nameof(TrackedNote.MaybeWhen));

        note.MaybeWhen = new DateTime(utc.Ticks, DateTimeKind.Utc);
        Assert.False(note.SpoIsChanged(slot));

        note.MaybeWhen = new DateTime(utc.Ticks, DateTimeKind.Local);
        Assert.True(note.SpoIsChanged(slot));

        note.SpoAcceptChanges();
        note.MaybeWhen = null;
        Assert.True(note.SpoIsChanged(slot));
    }

    [Fact]
    public void DateTimeOffsetComparesTicksAndOffset()
    {
        var at = new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.FromHours(1));
        var note = Loaded(n => n.At = at);
        var slot = TrackedNote.Slot(nameof(TrackedNote.At));

        note.At = new DateTimeOffset(at.Ticks, TimeSpan.FromHours(1));
        Assert.False(note.SpoIsChanged(slot));

        note.At = at.ToUniversalTime(); // the same instant with another offset
        Assert.True(note.SpoIsChanged(slot));
    }

    [Fact]
    public void ByteArrayComparesContent()
    {
        var note = Loaded(n => n.Data = [1, 2]);
        var slot = TrackedNote.Slot(nameof(TrackedNote.Data));

        note.Data = [1, 2];
        Assert.False(note.SpoIsChanged(slot));

        note.Data = [1, 3];
        Assert.True(note.SpoIsChanged(slot));
    }

    [Fact]
    public void ByteArrayEditedInPlaceIsNotNoticed()
    {
        var note = Loaded(n => n.Data = [1, 2]);

        note.Data![0] = 9;
        note.Data = note.Data; // the same array: nothing to compare against

        Assert.False(note.SpoHasChanges);
    }

    [Fact]
    public void StringComparesOrdinal()
    {
        var note = Loaded(n => n.Title = "é"); // U+00E9

        note.Title = "é"; // canonically equal, not ordinal-equal
        Assert.True(note.SpoIsChanged(TitleSlot));

        note.SpoAcceptChanges();
        note.Title = "É";
        Assert.True(note.SpoIsChanged(TitleSlot));
    }

    [Fact]
    public void OtherTypesUseTheirEquality()
    {
        var note = Loaded(n => n.Count = 5);
        var slot = TrackedNote.Slot(nameof(TrackedNote.Count));

        note.Count = 5;
        Assert.False(note.SpoIsChanged(slot));

        note.Count = 6;
        Assert.True(note.SpoIsChanged(slot));
    }

    // ---- set back, old values, commit ----

    [Fact]
    public void SettingTheOriginalBackKeepsTheBitAndTheFirstOldValue()
    {
        var note = Loaded(n => n.Title = "a");

        note.Title = "b";
        note.Title = "c";
        note.Title = "a";

        Assert.True(note.SpoIsChanged(TitleSlot));
        Assert.Equal("a", note.SpoOldValue(TitleSlot));
    }

    [Fact]
    public void AcceptChangesClearsBitsAndOldValuesAndTheNextChangeKeepsTheNewBaseline()
    {
        var note = Loaded(n => n.Title = "a");
        note.Title = "b";

        note.SpoAcceptChanges();
        Assert.False(note.SpoHasChanges);
        Assert.Null(note.SpoOldValue(TitleSlot));

        note.Title = "c";
        Assert.Equal("b", note.SpoOldValue(TitleSlot));
    }

    [Fact]
    public void NoAcceptChangesAfterAFailedCommitKeepsBitsAndOldValues()
    {
        var note = Loaded(n => n.Title = "a");
        note.Title = "b";

        // A failed or cancelled commit never calls SpoAcceptChanges (D-30, D-106).
        Assert.True(note.SpoIsChanged(TitleSlot));
        Assert.Equal("a", note.SpoOldValue(TitleSlot));
    }

    // ---- IsLoading ----

    [Fact]
    public void WhileLoadingSettersOnlyStore()
    {
        var note = new TrackedNote();
        var log = Listen(note);

        note.SpoBeginLoading();
        Assert.True(note.IsLoading);
        Assert.False(note.SetTitle("a"));
        Assert.False(note.SetMemo("m"));
        note.Amount = 2m;

        Assert.Equal("a", note.Title);
        Assert.Equal("m", note.Memo);
        Assert.Equal(2m, note.Amount);
        Assert.False(note.SpoHasChanges);
        Assert.Empty(log);

        note.SpoEndLoading();
        Assert.False(note.IsLoading);
        Assert.True(note.SpoIsCommitted);
    }

    [Fact]
    public void LoadingMaySetTheIdOfACommittedObject()
    {
        var note = Loaded();
        var id = Guid.CreateVersion7();

        note.SpoBeginLoading(); // a refresh reads the row again
        note.OwnId = id;
        note.SpoEndLoading();

        Assert.Equal(id, note.Id);
    }

    // ---- events ----

    [Fact]
    public void OnChangedRunsBeforePropertyChangedOncePerRealChange()
    {
        var note = Loaded(n => n.Title = "a");
        var log = Listen(note);

        note.Title = "b";
        note.Title = "b";

        Assert.Equal(["OnChanged Title a -> b", "PropertyChanged Title"], log);
    }

    [Fact]
    public void EveryRealChangeRaisesBothEventsAgain()
    {
        var note = Loaded(n => n.Title = "a");
        var log = Listen(note);

        note.Title = "b";
        note.Title = "a";

        Assert.Equal(4, log.Count);
        Assert.Equal("OnChanged Title b -> a", log[2]);
    }

    [Fact]
    public void CallerMemberNameStyleRaisesWithThePropertyName()
    {
        var note = Loaded();
        var names = new List<string?>();
        note.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        note.Amount = 3m;

        Assert.Equal([nameof(TrackedNote.Amount)], names);
    }

    [Fact]
    public void PropertyChangedArgumentsAreCachedPerName()
    {
        var note = Loaded();
        var args = new List<PropertyChangedEventArgs>();
        note.PropertyChanged += (_, e) => args.Add(e);

        note.Title = "a";
        note.Title = "b";
        new TrackedNote().Title = "c"; // no listener: nothing raised

        Assert.Equal(2, args.Count);
        Assert.Same(args[0], args[1]);
    }

    [Fact]
    public void NoBackingFieldStyleTracksLikeAField()
    {
        var note = Loaded();
        var log = Listen(note);
        var slot = TrackedNote.Slot(nameof(TrackedNote.Memo));

        Assert.Null(note.Memo);
        Assert.True(note.SetMemo("x"));
        Assert.False(note.SetMemo("x"));

        Assert.Equal("x", note.Memo);
        Assert.True(note.SpoIsChanged(slot));
        Assert.Null(note.SpoOldValue(slot));
        Assert.Equal(["OnChanged Memo  -> x", "PropertyChanged Memo"], log);
    }

    // ---- P1.F2.R1: the style without a backing field stores before it notifies ----

    [Fact]
    public void NoBackingFieldStyleStoresBeforeOnChangedAndPropertyChanged()
    {
        var thing = new Unbacked();
        var seenByListener = new List<string>();
        thing.PropertyChanged += (_, e) => seenByListener.Add(e.PropertyName == nameof(Unbacked.Memo) ? $"Memo={thing.Memo}" : $"Count={thing.Count}");

        thing.Memo = "first";
        thing.Count = 5;

        Assert.Equal(["OnChanged Memo new=first getter=first", "OnChanged Count new=5 getter=5"], thing.Seen);
        Assert.Equal(["Memo=first", "Count=5"], seenByListener);
    }

    [Fact]
    public void NoBackingFieldStyleKeepsTheSameStateAsAFieldWhenOnChangedThrows()
    {
        var unbacked = new Unbacked { Fail = true };
        var backed = new Backed();

        Assert.Throws<InvalidOperationException>(() => unbacked.Memo = "x");
        Assert.Throws<InvalidOperationException>(() => backed.Memo = "x");

        Assert.Equal((backed.Memo, backed.SpoIsChanged(1), backed.SpoOldValue(1)), (unbacked.Memo, unbacked.SpoIsChanged(1), unbacked.SpoOldValue(1)));
        Assert.Equal("x", unbacked.Memo);
        Assert.True(unbacked.SpoIsChanged(1));
    }

    [Fact]
    public void NoBackingFieldStyleStoresNothingWhenTheOwnerRefusesTheId()
    {
        var thing = new Unbacked();
        thing.SpoAttach(new RefusingOwner());

        Assert.Throws<InvalidOperationException>(() => thing.UnbackedId = Guid.CreateVersion7());

        Assert.Equal(Guid.Empty, thing.UnbackedId);
        Assert.False(thing.SpoIsChanged(0));
        Assert.Empty(thing.Seen);
    }

    [Fact]
    public void NoBackingFieldStyleOnlyStoresWhileLoading()
    {
        var thing = new Unbacked();
        thing.SpoBeginLoading();
        thing.Memo = "row";
        thing.SpoEndLoading();

        Assert.Equal("row", thing.Memo);
        Assert.False(thing.SpoHasChanges);
        Assert.Empty(thing.Seen);
    }

    // ---- P1.F2.R1: a class without an OnChanged override boxes nothing ----

    [Fact]
    public void ARealChangeOfAnIntAllocatesNothingWhenTheClassDeclaresNoSetterHook()
    {
        var thing = new NoSetterHooks();
        thing.Low = 1;
        thing.Low = 2; // the old-value store exists from here on
        ChangeLow(thing, 0); // warm up: tiered JIT and on-stack replacement allocate on the first run of the loop

        var before = GC.GetAllocatedBytesForCurrentThread();
        ChangeLow(thing, 1000);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1999, thing.Low);
    }

    private static void ChangeLow(NoSetterHooks thing, int start)
    {
        for (var i = 0; i < 1000; i++)
            thing.Low = start + i;
    }

    [Fact]
    public void PropertyChangedIsStillRaisedWhenOnChangedIsSkipped()
    {
        var thing = new NoSetterHooks();
        var names = new List<string?>();
        thing.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        thing.Low = 3;

        Assert.Equal([nameof(NoSetterHooks.Low)], names);
    }

    [Fact]
    public void AnOverrideInAClassWithoutGeneratedCodeStillRuns()
    {
        var late = new LateOnChanged();
        var plain = new WideThing(); // hand-written, declares nothing: every setter hook is called

        late.Low = 3;
        plain.Low = 3;

        Assert.Equal(1, late.Calls);
        Assert.True(plain.SpoIsChanged(1));
    }

    // ---- P1.F4.7: OnChanging and PropertyChanging (D-119) ----

    private static List<string> ListenBoth(Watched thing)
    {
        thing.PropertyChanging += (_, e) => thing.Log.Add($"PropertyChanging {e.PropertyName} getter={thing.Now(e.PropertyName)}");
        thing.PropertyChanged += (_, e) => thing.Log.Add($"PropertyChanged {e.PropertyName} getter={thing.Now(e.PropertyName)}");
        return thing.Log;
    }

    [Fact]
    public void TheChangingNotificationsRunBeforeTheValueIsStoredAndTheChangedOnesAfter()
    {
        var thing = new Watched();
        var log = ListenBoth(thing);

        thing.Title = "a";

        Assert.Equal(
            [
                "OnChanging Title null -> a getter=null",
                "PropertyChanging Title getter=null",
                "OnChanged Title null -> a getter=a",
                "PropertyChanged Title getter=a",
            ],
            log);
    }

    [Fact]
    public void TheStyleWithoutABackingFieldNotifiesInTheSameOrder()
    {
        var thing = new Watched();
        var log = ListenBoth(thing);

        thing.Count = 5;

        Assert.Equal(
            [
                "OnChanging Count 0 -> 5 getter=0",
                "PropertyChanging Count getter=0",
                "OnChanged Count 0 -> 5 getter=5",
                "PropertyChanged Count getter=5",
            ],
            log);
    }

    [Fact]
    public void NoChangingNotificationForAnEqualValue()
    {
        var thing = new Watched { Title = "a", Count = 5 };
        var log = ListenBoth(thing);
        log.Clear();

        thing.Title = "a";
        thing.Count = 5;

        Assert.Empty(log);
    }

    [Fact]
    public void NoChangingNotificationWhileLoading()
    {
        var thing = new Watched();
        var log = ListenBoth(thing);

        thing.SpoBeginLoading();
        thing.Title = "row";
        thing.Count = 7;
        thing.SpoEndLoading();

        Assert.Empty(log);
        Assert.Equal(("row", 7), (thing.Title, thing.Count));
    }

    [Fact]
    public void AThrowingOnChangingStoresNothingAndTracksNoChange()
    {
        var thing = new Watched { Title = "a", Count = 5 };
        thing.SpoAcceptChanges();
        var log = ListenBoth(thing);
        log.Clear();
        thing.Fault = "OnChanging";

        Assert.Equal("fault in OnChanging", Assert.Throws<InvalidOperationException>(() => thing.Title = "b").Message);
        Assert.Throws<InvalidOperationException>(() => thing.Count = 6);

        Assert.Equal(("a", 5), (thing.Title, thing.Count));
        Assert.False(thing.SpoHasChanges);
        Assert.Null(thing.SpoOldValue(1));
        Assert.Equal(["OnChanging Title a -> b getter=a", "OnChanging Count 5 -> 6 getter=5"], log); // nothing ran behind the hook
    }

    [Fact]
    public void AThrowingPropertyChangingListenerStoresNothingAndTracksNoChange()
    {
        var thing = new Watched { Title = "a" };
        thing.SpoAcceptChanges();
        thing.PropertyChanging += (_, _) => throw new InvalidOperationException("listener");
        var changed = 0;
        thing.PropertyChanged += (_, _) => changed++;

        Assert.Throws<InvalidOperationException>(() => thing.Title = "b");

        Assert.Equal("a", thing.Title);
        Assert.False(thing.SpoHasChanges);
        Assert.Equal(0, changed);
    }

    [Fact]
    public void AThrowingOnChangingLeavesTheOwnersKeyMapAlone()
    {
        var owner = new RecordingOwner();
        var thing = new Watched { Fault = "OnChanging" };
        thing.SpoAttach(owner);

        Assert.Throws<InvalidOperationException>(() => thing.Id = Guid.CreateVersion7());

        Assert.Equal(0, owner.IdChanges);
        Assert.Equal(Guid.Empty, thing.Id);
    }

    [Fact]
    public void PropertyChangingArgumentsAreCachedPerName()
    {
        var thing = new Watched();
        var args = new List<PropertyChangingEventArgs>();
        thing.PropertyChanging += (_, e) => args.Add(e);

        thing.Title = "a";
        thing.Title = "b";

        Assert.Equal(2, args.Count);
        Assert.Same(args[0], args[1]);
        Assert.Equal(nameof(Watched.Title), args[0].PropertyName);
    }

    [Fact]
    public void EveryEntityIsINotifyPropertyChanging() =>
        Assert.IsAssignableFrom<INotifyPropertyChanging>(new WideThing());

    [Fact]
    public void OnlyTheSetterHooksTheClassDeclaresAreCalled()
    {
        var thing = new ChangingOnly();

        thing.Low = 1;
        thing.Low = 2;

        Assert.Equal(2, thing.Calls);
    }

    [Fact]
    public void ARealChangeAllocatesNothingWithoutOverridesAndListeners()
    {
        var thing = new NoSetterHooks();
        thing.Low = 1;
        thing.Low = 2; // the old-value store exists from here on

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            thing.Low = 1000 + i;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void APropertyChangingListenerCostsNoAllocationAfterTheFirstRaise()
    {
        var thing = new NoSetterHooks();
        var raised = 0;
        thing.PropertyChanging += (_, _) => raised++;
        thing.Low = 1;
        thing.Low = 2; // the event args are cached and the old-value store exists from here on

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            thing.Low = 1000 + i;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1002, raised);
    }

    // ---- unknown names and slots ----

    [Theory]
    [InlineData("en-US", "'Nope' is not a persistent property of 'TrackedNote'.")]
    [InlineData("fr-FR", "'Nope' is not a persistent property of 'TrackedNote'.")]
    [InlineData("de-DE", "'Nope' ist keine persistente Eigenschaft von 'TrackedNote'.")]
    [InlineData("hr-HR", "'Nope' nije trajno svojstvo entiteta 'TrackedNote'.")]
    [InlineData("es-ES", "'Nope' no es una propiedad persistente de 'TrackedNote'.")]
    public void UnknownPropertyNameThrowsALocalisedMessage(string culture, string expected)
    {
        var note = new TrackedNote();
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var set = Assert.Throws<ArgumentException>(() => note.SetUnknown("Nope", "x"));
            var get = Assert.Throws<ArgumentException>(() => note.GetUnknown("Nope"));

            Assert.StartsWith(expected, set.Message, StringComparison.Ordinal);
            Assert.Equal("propertyName", set.ParamName);
            Assert.StartsWith(expected, get.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
        Assert.Null(note.Title);
    }

    [Fact]
    public void NamesAreMatchedOrdinally()
    {
        var note = new TrackedNote();

        Assert.Throws<ArgumentException>(() => note.SetUnknown("title", "x"));
    }

    [Fact]
    public void ANegativeSlotIsRejected()
    {
        var note = new TrackedNote();

        Assert.Throws<ArgumentOutOfRangeException>(() => note.SetBySlot(-1, "x"));
    }

    [Fact]
    public void SlotsAboveSixtyFourAreTracked()
    {
        var wide = new WideThing();
        wide.SpoBeginLoading();
        wide.P70 = 1;
        wide.SpoEndLoading();

        wide.P70 = 2;
        wide.P130 = 3;

        Assert.False(wide.SpoIsChanged(1));
        Assert.False(wide.SpoIsChanged(69));
        Assert.True(wide.SpoIsChanged(70));
        Assert.False(wide.SpoIsChanged(71));
        Assert.True(wide.SpoIsChanged(130));
        Assert.False(wide.SpoIsChanged(500));
        Assert.Equal(1, wide.SpoOldValue(70));
        Assert.Equal(0, wide.SpoOldValue(130));

        wide.SpoAcceptChanges();
        Assert.False(wide.SpoHasChanges);
        Assert.False(wide.SpoIsChanged(70));
    }

    [Fact]
    public void ASlotAboveSixtyFourAloneMakesTheObjectChanged()
    {
        var wide = new WideThing();

        wide.P130 = 1;

        Assert.True(wide.SpoHasChanges);
        Assert.False(wide.SpoIsChanged(0));
    }

    // ---- owner link ----

    [Fact]
    public void AnObjectJoinsOneObjectSpace()
    {
        var note = new TrackedNote();
        object first = new(), second = new();

        note.SpoAttach(first);
        note.SpoAttach(first); // the same one again is fine

        var ex = Assert.Throws<SpoObjectStateException>(() => note.SpoAttach(second));
        Assert.Equal(SpoObjectStateException.OwnedByOtherObjectSpace, ex.Code);
        Assert.Equal("SPO1074", ex.Code);
        Assert.Equal(nameof(TrackedNote), ex.Entity);
        Assert.Same(first, note.SpoOwner);
    }

    [Fact]
    public void ADetachedObjectMayJoinAnotherObjectSpace()
    {
        var note = new TrackedNote();
        object first = new(), second = new();
        note.SpoAttach(first);

        note.SpoDetach();
        note.SpoAttach(second);

        Assert.Same(second, note.SpoOwner);
    }

    // ---- an empty Id on a tracked object (SPO1078) ----

    [Fact]
    public void AnEmptyStringIdOnAnOwnedObjectIsRefusedAndChangesNothing()
    {
        var e = new StringKeyed { Id = "a" };
        e.SpoAttach(new object());

        foreach (var set in new Action[] { () => e.Id = "", () => e.Id = null! })
            Assert.Equal("SPO1078", Assert.Throws<SpoObjectStateException>(set).Code);

        Assert.Equal("a", e.Id);
        Assert.Equal(SpoObjectStateException.IdEmpty, "SPO1078");
    }

    [Fact]
    public void AnEmptyGuidIdOnAnOwnedObjectIsRefused()
    {
        var id = Guid.CreateVersion7();
        var e = new GuidLite { Id = id };
        e.SpoAttach(new object());

        var ex = Assert.Throws<SpoObjectStateException>(() => e.Id = Guid.Empty);

        Assert.Equal("SPO1078", ex.Code);
        Assert.Equal(id, e.Id);
    }

    [Fact]
    public void AnEmptyIdOnAnUnownedObjectIsAllowedAndZeroIsAValidNumericKey()
    {
        var s = new StringKeyed { Id = "a" };
        s.Id = "";
        var g = new GuidLite { Id = Guid.CreateVersion7() };
        g.Id = Guid.Empty;
        var i = new IntKeyed { Id = 1 };
        i.SpoAttach(new object());
        i.Id = 0;

        Assert.Equal("", s.Id);
        Assert.Equal(Guid.Empty, g.Id);
        Assert.Equal(0, i.Id);
    }

    [Fact]
    public void ACommittedOwnedObjectKeepsSpo1072WhenTheNewIdIsEmpty()
    {
        var e = new StringKeyed { Id = "a" };
        e.SpoAttach(new object());
        e.SpoAcceptChanges();

        Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => e.Id = "").Code);
    }

    // ---- Id rules (D-110) ----

    [Fact]
    public void ANewObjectsIdMayChangeAndIsTracked()
    {
        var note = new TrackedNote();
        var id = Guid.CreateVersion7();

        note.OwnId = id;
        note.OwnId = Guid.CreateVersion7();

        Assert.True(note.SpoIsChanged(0));
        Assert.Equal(Guid.Empty, note.SpoOldValue(0));
    }

    [Fact]
    public void StringIntAndLongIdsMayChangeUntilTheFirstCommit()
    {
        var text = new StringKeyed { Id = "a" };
        text.Id = "b";
        var number = new IntKeyed { Id = 0 };
        number.Id = 7;
        var big = new LongKeyed { Id = 1 };
        big.Id = 2;

        Assert.Equal("b", text.Id);
        Assert.Equal(7, number.Id);
        Assert.Equal(2, big.Id);
    }

    [Fact]
    public void AFailedCommitLeavesTheIdChangeable()
    {
        var text = new StringKeyed { Id = "a" };

        // No SpoAcceptChanges: the "committed once" bit is set only on success.
        text.Id = "b";

        Assert.False(text.SpoIsCommitted);
        Assert.Equal("b", text.Id);
    }

    [Theory]
    [InlineData("string")]
    [InlineData("int")]
    [InlineData("long")]
    [InlineData("Guid")]
    public void SettingTheIdAfterTheFirstCommitIsATypedError(string keyType)
    {
        SPOLiteObject entity;
        Action set;
        switch (keyType)
        {
            case "string": { var e = new StringKeyed { Id = "a" }; (entity, set) = (e, () => e.Id = "b"); break; }
            case "int": { var e = new IntKeyed { Id = 1 }; (entity, set) = (e, () => e.Id = 2); break; }
            case "long": { var e = new LongKeyed { Id = 1 }; (entity, set) = (e, () => e.Id = 2); break; }
            default: { var e = new GuidLite { Id = Guid.CreateVersion7() }; (entity, set) = (e, () => e.Id = Guid.CreateVersion7()); break; }
        }

        entity.SpoAcceptChanges();
        var ex = Assert.Throws<SpoObjectStateException>(set);

        Assert.Equal(SpoObjectStateException.IdCommitted, ex.Code);
        Assert.Equal("SPO1072", ex.Code);
        Assert.False(entity.SpoHasChanges);
    }

    [Fact]
    public void SettingTheIdOfALoadedObjectIsATypedError()
    {
        var note = Loaded();
        var id = note.Id;

        var ex = Assert.Throws<SpoObjectStateException>(() => note.OwnId = Guid.CreateVersion7());

        Assert.Equal(SpoObjectStateException.IdCommitted, ex.Code);
        Assert.Equal(id, note.Id);
        Assert.False(note.SpoHasChanges);
    }

    [Fact]
    public void AfterTheFirstCommitEvenTheSameIdIsRefused()
    {
        var text = new StringKeyed { Id = "a" };
        text.SpoAcceptChanges();

        // The Id checks come before the comparison (card order): an Id setter is a mistake once the Id is fixed.
        Assert.Throws<SpoObjectStateException>(() => text.Id = "a");
    }

    [Theory]
    [InlineData("string")]
    [InlineData("int")]
    [InlineData("long")]
    public void SettingTheIdAfterLinkingIsATypedError(string keyType)
    {
        Action set = keyType switch
        {
            "string" => Linked(new StringKeyed { Id = "a" }, e => e.Id = "b"),
            "int" => Linked(new IntKeyed { Id = 1 }, e => e.Id = 2),
            _ => Linked(new LongKeyed { Id = 1 }, e => e.Id = 2),
        };

        var ex = Assert.Throws<SpoObjectStateException>(set);

        Assert.Equal(SpoObjectStateException.IdLinked, ex.Code);
        Assert.Equal("SPO1073", ex.Code);

        static Action Linked<T>(T entity, Action<T> set) where T : SPOLiteObject
        {
            entity.SpoMarkLinkedCore(null);
            Assert.True(entity.SpoIsLinked);
            return () => set(entity);
        }
    }

    [Fact]
    public void LinkedWinsOverCommittedInTheError()
    {
        var text = new StringKeyed { Id = "a" };
        text.SpoAcceptChanges();
        text.SpoMarkLinkedCore(null);

        var ex = Assert.Throws<SpoObjectStateException>(() => text.Id = "b");

        Assert.Equal(SpoObjectStateException.IdLinked, ex.Code);
    }

    [Theory]
    [InlineData("de-DE", "Die Id von 'StringKeyed' kann nicht geändert werden")]
    [InlineData("hr-HR", "Id entiteta 'StringKeyed' ne može se promijeniti")]
    [InlineData("es-ES", "El Id de 'StringKeyed' no puede cambiar")]
    [InlineData("en-US", "The Id of 'StringKeyed' cannot change")]
    public void TheIdErrorIsLocalised(string culture, string expected)
    {
        var text = new StringKeyed { Id = "a" };
        text.SpoAcceptChanges();
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var ex = Assert.Throws<SpoObjectStateException>(() => text.Id = "b");
            Assert.StartsWith(expected, ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void OtherPropertiesStayChangeableAfterTheFirstCommit()
    {
        var text = new StringKeyed { Id = "a" };
        text.SpoAcceptChanges();
        text.SpoMarkLinkedCore(null);

        text.Name = "n";

        Assert.True(text.SpoIsChanged(1));
    }

    // ---- system path (D-106) ----

    [Fact]
    public void SystemWritesNeverMarkTheObjectChangedOrRaiseEvents()
    {
        var note = Loaded();
        var log = Listen(note);
        var now = new DateTime(2026, 11, 9, 15, 0, 0, DateTimeKind.Utc);

        Assert.True(note.SpoHasSystemFields);
        note.SystemCreatedAt = now;
        note.SystemModifiedAt = now;
        note.SystemIsDeleted = true;
        note.SystemDeletedAt = now;
        note.SystemVersion = 2;

        Assert.Equal((now, now, true, (DateTime?)now, 2L), (note.CreatedAt, note.ModifiedAt, note.IsDeleted, note.DeletedAt, note.Version));
        Assert.Equal((now, now, true, (DateTime?)now, 2L),
            (note.SystemCreatedAt, note.SystemModifiedAt, note.SystemIsDeleted, note.SystemDeletedAt, note.SystemVersion));
        Assert.False(note.SpoHasChanges);
        Assert.Empty(log);
    }

    [Fact]
    public void ASystemKeyNeverMarksTheObjectChangedAndPassesTheIdCheck()
    {
        var lite = new GuidLite();
        var id = Guid.CreateVersion7();

        lite.SystemSetId(id);
        Assert.Equal(id, lite.Id);
        Assert.False(lite.SpoHasChanges);

        lite.SpoAcceptChanges();
        lite.SystemSetId(Guid.Empty); // Core's own write, never the application's
        Assert.Equal(Guid.Empty, lite.Id);
    }

    [Fact]
    public void ApplicationWritesOfSystemFieldsAreTracked()
    {
        var note = Loaded();

        note.OwnVersion = 9;
        note.OwnIsDeleted = true;

        Assert.True(note.SpoIsChanged(5));
        Assert.True(note.SpoIsChanged(3));
        Assert.Equal(0L, note.SpoOldValue(5));
    }

    [Fact]
    public void ALiteObjectHasNoSystemFields()
    {
        var lite = new GuidLite();

        Assert.False(lite.SpoHasSystemFields);
        Assert.Throws<InvalidOperationException>(() => lite.SystemVersion = 1);
        Assert.Throws<InvalidOperationException>(() => _ = lite.SystemCreatedAt);
    }

    [Theory]
    [InlineData(nameof(SPOObject<Guid>.CreatedAt), 1)]
    [InlineData(nameof(SPOObject<Guid>.ModifiedAt), 2)]
    [InlineData(nameof(SPOObject<Guid>.IsDeleted), 3)]
    [InlineData(nameof(SPOObject<Guid>.DeletedAt), 4)]
    [InlineData(nameof(SPOObject<Guid>.Version), 5)]
    public void BaseFieldsHaveTheirFixedSlots(string property, int slot)
    {
        var note = Loaded();
        var now = new DateTime(2026, 11, 9, 15, 0, 0, DateTimeKind.Utc);

        switch (property)
        {
            case nameof(note.CreatedAt): note.OwnCreatedAt = now; break;
            case nameof(note.ModifiedAt): note.OwnModifiedAt = now; break;
            case nameof(note.IsDeleted): note.OwnIsDeleted = true; break;
            case nameof(note.DeletedAt): note.OwnDeletedAt = now; break;
            default: note.OwnVersion = 3; break;
        }

        Assert.True(note.SpoIsChanged(slot));
        for (var other = 0; other <= 8; other++)
            Assert.Equal(other == slot, note.SpoIsChanged(other));
    }

    [Fact]
    public void OwnSlotChangeFollowedByBaseSlotChangeKeepsBothOldValues()
    {
        var owner = new object();
        var note = Loaded(n =>
        {
            n.Title = "initial";
            n.Amount = 2.5m;
            n.OwnVersion = 4;
        });
        note.SpoAttach(owner, entitySlotCount: 15);

        note.Title = "updated";
        note.Amount = 7.5m;
        note.OwnVersion = 5;

        Assert.Equal("initial", note.SpoOldValue(TitleSlot));
        Assert.Equal(2.5m, note.SpoOldValue(TrackedNote.Slot(nameof(TrackedNote.Amount))));
        Assert.Equal(4L, note.SpoOldValue(5));
    }
}
