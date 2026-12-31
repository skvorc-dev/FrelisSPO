using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using System.Collections.ObjectModel;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The key of one row: one value per key column, in key-column order (D-60).</summary>
/// <remarks>
/// Immutable; two keys are equal when they hold equal values in the same order. Values are CLR values of the key columns
/// (today one value: a <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> or <see cref="long"/>, D-110); they are never null and never arrays, because an array has no value equality.
/// A key does not know its entity or table, and it does not check that its values fit them; whoever uses it does.
/// Composite keys and database-generated keys are not available yet.
/// </remarks>
public sealed class SpoKeyValue : IEquatable<SpoKeyValue>
{
    private readonly object first;
    private readonly object[]? composite;
    private ReadOnlyCollection<object>? values;

    /// <summary>Creates a key from its values, in key-column order.</summary>
    /// <param name="values">One or more values, none of them null or an array.</param>
    /// <exception cref="ArgumentException">There is no value, or a value is null or an array.</exception>
    public SpoKeyValue(params ReadOnlySpan<object> values)
    {
        if (values.IsEmpty)
            throw new ArgumentException(AbstractionsMessages.KeyValueInvalid, nameof(values));
        if (values.Length == 1)
        {
            var single = values[0];
            if (single is null or Array)
                throw new ArgumentException(AbstractionsMessages.KeyValueInvalid, nameof(values));
            first = single;
            return;
        }
        var copy = new object[values.Length];
        for (var i = 0; i < copy.Length; i++)
            copy[i] = values[i] is null or Array ? throw new ArgumentException(AbstractionsMessages.KeyValueInvalid, nameof(values)) : values[i];
        first = copy[0];
        composite = copy;
    }

    internal SpoKeyValue(object single)
    {
        if (single is null or Array)
            throw new ArgumentException(AbstractionsMessages.KeyValueInvalid, nameof(single));
        first = single;
    }

    /// <summary>The values, in key-column order; at least one.</summary>
    public IReadOnlyList<object> Values => values ??= new ReadOnlyCollection<object>(composite ?? [first]);

    /// <summary>The number of values.</summary>
    public int Count => composite?.Length ?? 1;

    /// <summary>The value at <paramref name="index"/> without allocating <see cref="Values"/>.</summary>
    internal object ValueAt(int index) => composite is null ? (index == 0 ? first : throw new ArgumentOutOfRangeException(nameof(index))) : composite[index];

    /// <summary>Creates the key of a single <see cref="Guid"/> key column, so code written for <see cref="Guid"/> keys keeps compiling.</summary>
    /// <param name="value">The key.</param>
    public static implicit operator SpoKeyValue(Guid value) => new((object)value);

    /// <summary>Creates the key of a single <see cref="string"/> key column (KEY-01).</summary>
    /// <param name="value">The key; null or empty never identifies a row.</param>
    public static implicit operator SpoKeyValue(string value) => new((object)(value ?? throw new ArgumentNullException(nameof(value))));

    /// <summary>Creates the key of a single <see cref="int"/> key column (KEY-01). For a <see cref="long"/> key pass a <see cref="long"/> (for example <c>5L</c>): the CLR type counts.</summary>
    /// <param name="value">The key.</param>
    public static implicit operator SpoKeyValue(int value) => new((object)value);

    /// <summary>Creates the key of a single <see cref="long"/> key column (KEY-01).</summary>
    /// <param name="value">The key.</param>
    public static implicit operator SpoKeyValue(long value) => new((object)value);

    /// <summary>Creates the key of a single <see cref="Guid"/> key column.</summary>
    /// <param name="value">The key.</param>
    /// <returns>The key.</returns>
    public static SpoKeyValue FromGuid(Guid value) => new((object)value);

    /// <summary>Tells whether both keys hold equal values in the same order.</summary>
    /// <param name="other">The other key.</param>
    public bool Equals(SpoKeyValue? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        if (composite is null)
            return other.composite is null && first.Equals(other.first);
        if (other.composite is null || composite.Length != other.composite.Length)
            return false;
        for (var i = 0; i < composite.Length; i++)
            if (!composite[i].Equals(other.composite[i]))
                return false;
        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as SpoKeyValue);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        if (composite is null)
        {
            hash.Add(first);
            return hash.ToHashCode();
        }
        for (var i = 0; i < composite.Length; i++)
            hash.Add(composite[i]);
        return hash.ToHashCode();
    }

    /// <summary>Tells whether both keys are null or equal.</summary>
    /// <param name="left">The first key to compare.</param>
    /// <param name="right">The second key to compare.</param>
    public static bool operator ==(SpoKeyValue? left, SpoKeyValue? right) => left?.Equals(right) ?? right is null;

    /// <summary>Tells whether the keys differ.</summary>
    /// <param name="left">The first key to compare.</param>
    /// <param name="right">The second key to compare.</param>
    public static bool operator !=(SpoKeyValue? left, SpoKeyValue? right) => !(left == right);

    /// <summary>Formats a single Guid, string, int or long key as invariant text.</summary>
    /// <exception cref="SpoKeyTextException">The key is composite or has an unsupported value type.</exception>
    public string ToKeyText() => composite is null ? first switch
    {
        Guid value => value.ToString("D"),
        string value => value,
        int value => value.ToString(CultureInfo.InvariantCulture),
        long value => value.ToString(CultureInfo.InvariantCulture),
        _ => throw new SpoKeyTextException(),
    } : throw new SpoKeyTextException();

    /// <summary>Parses invariant text for a single Guid, string, int or long key column.</summary>
    /// <param name="text">The key text, with strings preserved exactly.</param>
    /// <param name="keyType">The CLR type of the key column.</param>
    /// <returns>The single-column key.</returns>
    /// <exception cref="SpoKeyTextException">The text is invalid or the key column type is unsupported.</exception>
    public static SpoKeyValue FromKeyText(string text, Type keyType)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(keyType);
        const NumberStyles integer = NumberStyles.AllowLeadingSign;
        if (keyType == typeof(string))
            return text;
        if (keyType == typeof(Guid) && Guid.TryParseExact(text, "D", out var guid))
            return guid;
        if (keyType == typeof(int) && int.TryParse(text, integer, CultureInfo.InvariantCulture, out var i))
            return i;
        if (keyType == typeof(long) && long.TryParse(text, integer, CultureInfo.InvariantCulture, out var l))
            return l;
        throw new SpoKeyTextException();
    }

    /// <summary>The values, comma-separated in parentheses, for diagnostics.</summary>
    public override string ToString() => composite is null ? "(" + Text(first) + ")" : "(" + string.Join(", ", composite.Select(Text)) + ")";

    // A key is an identifier: the same key reads the same under every culture (some write a negative number with U+2212).
    private static string? Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture);
}
