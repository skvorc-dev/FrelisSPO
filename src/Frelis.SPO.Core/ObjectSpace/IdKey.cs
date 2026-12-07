using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The key of one row as the identity map holds it (D-96, card P1.F6.A11): a single <see cref="Guid"/>, <see cref="int"/>, <see cref="long"/>
/// or <see cref="string"/> key without a boxed value and without a <see cref="SpoKeyValue"/> object; any other key is kept as a
/// <see cref="SpoKeyValue"/>. Equality is that of <see cref="SpoKeyValue"/>: the CLR type of the value counts, so 5 and 5L differ.
/// </summary>
/// <remarks>Internal: the public API still speaks <see cref="SpoKeyValue"/>, which <see cref="ToKeyValue"/> creates when it is needed.</remarks>
internal readonly struct IdKey : IEquatable<IdKey>
{
    // Tells the kind of a number key; a string key holds the string and a composite or unusual key holds its SpoKeyValue instead.
    private static readonly object GuidKind = new();
    private static readonly object Int32Kind = new();
    private static readonly object Int64Kind = new();

    private readonly object reference;
    private readonly long low;
    private readonly long high;

    private IdKey(object reference, long low, long high)
    {
        this.reference = reference;
        this.low = low;
        this.high = high;
    }

    public static IdKey Of(Guid value)
    {
        ref var bytes = ref Unsafe.As<Guid, byte>(ref value);
        return new IdKey(GuidKind, Unsafe.ReadUnaligned<long>(ref bytes), Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref bytes, 8)));
    }

    public static IdKey Of(int value) => new(Int32Kind, value, 0);

    public static IdKey Of(long value) => new(Int64Kind, value, 0);

    public static IdKey Of(string value) => new(value, 0, 0);

    /// <summary>The key of a <see cref="SpoKeyValue"/>: without allocating for the four single-value key types.</summary>
    public static IdKey From(SpoKeyValue key)
    {
        if (key.Count != 1)
            return new IdKey(key, 0, 0);
        return key.ValueAt(0) switch
        {
            Guid g => Of(g),
            int i => Of(i),
            long l => Of(l),
            string s => Of(s),
            _ => new IdKey(key, 0, 0),
        };
    }

    public static implicit operator IdKey(SpoKeyValue key) => From(key);

    /// <summary>Reads the key of the current row, which the generated row code keeps in slot 0, as the key type of the entity says.</summary>
    public static IdKey Read(IdKind kind, ISpoRowReader reader) => kind switch
    {
        IdKind.Guid => Of(reader.GetGuid(0)),
        IdKind.Int32 => Of(reader.GetInt32(0)),
        IdKind.Int64 => Of(reader.GetInt64(0)),
        _ => Of(reader.GetString(0)),
    };

    /// <summary>The key of a value the generated row code boxed (hand-written metadata, the boxed path).</summary>
    public static IdKey OfBoxed(object value) => value switch
    {
        Guid g => Of(g),
        int i => Of(i),
        long l => Of(l),
        string s => Of(s),
        _ => From(new SpoKeyValue(value)),
    };

    /// <summary>Stores the key as the <c>Id</c> of a loading entity, as <c>SystemSetIdValue</c> does, without boxing a number or a <see cref="Guid"/>.</summary>
    public void SetOn(SPOLiteObject entity)
    {
        if (ReferenceEquals(reference, GuidKind))
            entity.SystemSetIdValue(ToGuid());
        else if (ReferenceEquals(reference, Int32Kind))
            entity.SystemSetIdValue((int)low);
        else if (ReferenceEquals(reference, Int64Kind))
            entity.SystemSetIdValue(low);
        else if (reference is string text)
            entity.SystemSetIdValue(text);
        else
            entity.SystemSetIdValue(Boxed());
    }

    /// <summary>Whether the entity's current <c>Id</c> is this key, as <c>SpoHasValidKey</c> says it, without allocating.</summary>
    public bool IsKeyOf(SPOLiteObject entity)
    {
        if (ReferenceEquals(reference, GuidKind))
            return entity.SpoHasValidKey(ToGuid());
        if (ReferenceEquals(reference, Int32Kind))
            return entity.SpoHasValidKey((int)low);
        if (ReferenceEquals(reference, Int64Kind))
            return entity.SpoHasValidKey(low);
        if (reference is string text)
            return entity.SpoHasValidKey(text);
        return entity.SpoHasValidKey(ToKeyValue());
    }

    private Guid ToGuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        MemoryMarshal.Write(bytes, in low);
        MemoryMarshal.Write(bytes[8..], in high);
        return new Guid(bytes);
    }

    /// <summary>The key as a <see cref="SpoKeyValue"/>, for the public API: a new object each call.</summary>
    public SpoKeyValue ToKeyValue()
    {
        if (reference is SpoKeyValue key)
            return key;
        return new SpoKeyValue(Boxed());
    }

    /// <summary>The key value as an object (the one value of a single-value key).</summary>
    public object Boxed()
    {
        if (ReferenceEquals(reference, GuidKind))
            return ToGuid();
        if (ReferenceEquals(reference, Int32Kind))
            return (int)low;
        if (ReferenceEquals(reference, Int64Kind))
            return low;
        return reference is SpoKeyValue key ? key.ValueAt(0) : reference;
    }

    public bool Equals(IdKey other)
    {
        if (ReferenceEquals(reference, other.reference))
            return low == other.low && high == other.high;
        if (reference is string text)
            return other.reference is string otherText && string.Equals(text, otherText, StringComparison.Ordinal);
        return reference is SpoKeyValue key && other.reference is SpoKeyValue otherKey && key.Equals(otherKey);
    }

    public override bool Equals(object? obj) => obj is IdKey other && Equals(other);

    public override int GetHashCode() => reference switch
    {
        string text => text.GetHashCode(),
        SpoKeyValue key => key.GetHashCode(),
        _ => HashCode.Combine(low, high),
    };
}

/// <summary>The CLR type of the single key column of an entity, as far as the identity map keeps it without boxing.</summary>
internal enum IdKind : byte
{
    Guid,
    Int32,
    Int64,
    Text,
}
