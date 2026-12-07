using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Unit.Entities;

// Hand-written entities for the tracking core: no generator, the slots are declared by hand as generated code will do (P1.F2.5).

/// <summary>An SPOObject with one property per D-30 comparer edge and each setter style.</summary>
internal sealed class TrackedNote : SPOObject<Guid>
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public long OwnVersion { get => Version; set => Version = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime OwnModifiedAt { get => ModifiedAt; set => ModifiedAt = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public bool OwnIsDeleted { get => IsDeleted; set => IsDeleted = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime? OwnDeletedAt { get => DeletedAt; set => DeletedAt = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime OwnCreatedAt { get => CreatedAt; set => CreatedAt = value; }

    private string? title;
    private decimal amount;
    private decimal? maybeAmount;
    private DateTime when;
    private DateTime? maybeWhen;
    private DateTimeOffset at;
    private byte[]? data;
    private int count;

    public List<string> Log { get; } = [];

    public string? Title { get => title; set => SetPropertyValue(nameof(Title), ref title, value); }

    // The [CallerMemberName] style.
    public decimal Amount { get => amount; set => SetPropertyValue(ref amount, value); }

    public decimal? MaybeAmount { get => maybeAmount; set => SetPropertyValue(nameof(MaybeAmount), ref maybeAmount, value); }

    public DateTime When { get => when; set => SetPropertyValue(nameof(When), ref when, value); }

    public DateTime? MaybeWhen { get => maybeWhen; set => SetPropertyValue(nameof(MaybeWhen), ref maybeWhen, value); }

    public DateTimeOffset At { get => at; set => SetPropertyValue(nameof(At), ref at, value); }

    public byte[]? Data { get => data; set => SetPropertyValue(nameof(Data), ref data, value); }

    public int Count { get => count; set => SetPropertyValue(nameof(Count), ref count, value); }

    // The style without a backing field.
    public string? Memo { get => GetPropertyValue<string?>(nameof(Memo)); set => SetPropertyValue(nameof(Memo), value); }

    public bool SetTitle(string? value) => SetPropertyValue(nameof(Title), ref title, value);

    public bool SetMemo(string? value) => SetPropertyValue(nameof(Memo), value);

    public bool SetUnknown(string name, string? value) => SetPropertyValue(name, ref title, value);

    public string? GetUnknown(string name) => GetPropertyValue<string?>(name);

    public bool SetBySlot(int slot, string? value) => SetPropertyValue(slot, nameof(Title), ref title, value);

    public static int Slot(string name) => name switch
    {
        nameof(Title) => 9,
        nameof(Amount) => 10,
        nameof(MaybeAmount) => 11,
        nameof(When) => 12,
        nameof(MaybeWhen) => 13,
        nameof(At) => 14,
        nameof(Data) => 15,
        nameof(Count) => 16,
        nameof(Memo) => 17,
        _ => -1,
    };

    protected override int SlotOf(string propertyName) => Slot(propertyName) is var slot and >= 0 ? slot : base.SlotOf(propertyName);

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) =>
        Log.Add($"OnChanged {propertyName} {oldValue} -> {newValue}");
}

/// <summary>An SPOLiteObject with fields far above slot 64.</summary>
internal sealed class WideThing : SPOLiteObject<long>
{
    private int low;
    private int p70;
    private int p130;

    public int Low { get => low; set => SetPropertyValue(1, nameof(Low), ref low, value); }

    public int P70 { get => p70; set => SetPropertyValue(70, nameof(P70), ref p70, value); }

    public int P130 { get => p130; set => SetPropertyValue(130, nameof(P130), ref p130, value); }
}

internal sealed class StringKeyed : SPOLiteObject<string>
{
    private string? name;

    public string? Name { get => name; set => SetPropertyValue(nameof(Name), ref name, value); }

    protected override int SlotOf(string propertyName) => propertyName == nameof(Name) ? 1 : base.SlotOf(propertyName);
}

internal sealed class IntKeyed : SPOLiteObject<int>
{
}

internal sealed class LongKeyed : SPOLiteObject<long>
{
}

internal sealed class GuidLite : SPOLiteObject<Guid>
{
}

/// <summary>Properties without a backing field whose hook and listeners read the value back through the getter (P1.F2.R1), and an
/// <c>Id</c> written in that style.</summary>
internal sealed class Unbacked : SPOLiteObject<Guid>
{
    public List<string> Seen { get; } = [];

    public bool Fail { get; set; }

    public string? Memo { get => GetPropertyValue<string?>(nameof(Memo)); set => SetPropertyValue(nameof(Memo), value); }

    public int Count { get => GetPropertyValue<int>(nameof(Count)); set => SetPropertyValue(nameof(Count), value); }

    public Guid UnbackedId { get => GetPropertyValue<Guid>(nameof(Id)); set => SetPropertyValue(nameof(Id), value); }

    protected override int SlotOf(string propertyName) => propertyName switch
    {
        nameof(Memo) => 1,
        nameof(Count) => 2,
        _ => base.SlotOf(propertyName),
    };

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue)
    {
        Seen.Add($"OnChanged {propertyName} new={newValue} getter={(propertyName == nameof(Memo) ? Memo : Count)}");
        if (Fail)
            throw new InvalidOperationException("fault in OnChanged");
    }
}

/// <summary>The field style of <see cref="Unbacked"/>, to compare the state after a throwing <c>OnChanged</c>.</summary>
internal sealed class Backed : SPOLiteObject<Guid>
{
    private string? memo;

    public string? Memo { get => memo; set => SetPropertyValue(1, nameof(Memo), ref memo, value); }

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) =>
        throw new InvalidOperationException("fault in OnChanged");
}

/// <summary>Declares, as generated code does, that the class overrides no setter hook: its setters box nothing (P1.F2.R1).</summary>
internal class NoSetterHooks : SPOLiteObject<long>
{
    private int low;

    public int Low { get => low; set => SetPropertyValue(1, nameof(Low), ref low, value); }

    protected override SpoHookMask SpoSetterHooks => GetType() == typeof(NoSetterHooks) ? SpoHookMask.None : base.SpoSetterHooks;
}

/// <summary>A class the generator never saw: its override must still run, although its parent declared none.</summary>
internal sealed class LateOnChanged : NoSetterHooks
{
    public int Calls { get; private set; }

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) => Calls++;
}

/// <summary>An owner that refuses every new <c>Id</c>.</summary>
internal sealed class RefusingOwner : ISpoObjectOwner
{
    public void OnIdChanging(SPOLiteObject entity, object? newId) => throw new InvalidOperationException("refused");

    public Guid NewGuidKey(SPOLiteObject entity) => Guid.CreateVersion7();
}

/// <summary>Logs both setter hooks with what the getter returns at that moment (P1.F4.7), in the field style and the style without one.</summary>
internal sealed class Watched : SPOLiteObject<Guid>
{
    private string? title;

    public List<string> Log { get; } = [];

    /// <summary>The hook that throws, or null.</summary>
    public string? Fault { get; set; }

    public string? Title { get => title; set => SetPropertyValue(1, nameof(Title), ref title, value); }

    public int Count { get => GetPropertyValue<int>(nameof(Count)); set => SetPropertyValue(nameof(Count), value); }

    public string Now(string? propertyName) => propertyName == nameof(Title) ? Title ?? "null" : Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected override int SlotOf(string propertyName) => propertyName switch
    {
        nameof(Title) => 1,
        nameof(Count) => 2,
        _ => base.SlotOf(propertyName),
    };

    protected override void OnChanging(string propertyName, object? oldValue, object? newValue)
    {
        Log.Add($"OnChanging {propertyName} {oldValue ?? "null"} -> {newValue ?? "null"} getter={Now(propertyName)}");
        if (Fault == nameof(OnChanging))
            throw new InvalidOperationException("fault in OnChanging");
    }

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) =>
        Log.Add($"OnChanged {propertyName} {oldValue ?? "null"} -> {newValue ?? "null"} getter={Now(propertyName)}");
}

/// <summary>Overrides only <c>OnChanging</c> and declares it as generated code does.</summary>
internal sealed class ChangingOnly : SPOLiteObject<long>
{
    private int low;

    public int Calls { get; private set; }

    public int Low { get => low; set => SetPropertyValue(1, nameof(Low), ref low, value); }

    protected override SpoHookMask SpoSetterHooks => SpoHookMask.OnChanging;

    protected override void OnChanging(string propertyName, object? oldValue, object? newValue) => Calls++;

    protected override void OnChanged(string propertyName, object? oldValue, object? newValue) =>
        throw new InvalidOperationException("OnChanged has no bit and must be skipped");
}

/// <summary>An owner that counts the <c>Id</c> changes it was asked about.</summary>
internal sealed class RecordingOwner : ISpoObjectOwner
{
    public int IdChanges { get; private set; }

    public void OnIdChanging(SPOLiteObject entity, object? newId) => IdChanges++;

    public Guid NewGuidKey(SPOLiteObject entity) => Guid.CreateVersion7();
}
