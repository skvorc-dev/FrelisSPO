using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using System.Text.Unicode;

namespace Frelis.SPO.Core.Remote;

/// <summary>The rules of application items on a remote execution context (card P1.F26.45), the one place for the server and the client.</summary>
/// <remarks>
/// A shared value is a <c>bool</c>, <c>int</c>, <c>long</c>, <c>decimal</c>, <c>string</c>, <c>Guid</c>, <c>DateTimeOffset</c> or <c>DateOnly</c>, or a
/// set of <c>string</c>, <c>Guid</c> or <c>int</c> with the default (for strings: ordinal) comparer. Both sides keep the same canonical value, a set as
/// a <see cref="FrozenSet{T}"/>, so one hook reads it with one type on both. Anything else is refused, never converted.
/// </remarks>
internal static class SpoRemoteItems
{
    /// <summary>The most shared items of one context.</summary>
    public const int MaxShared = 64;

    /// <summary>The default UTF-8 JSON budget for shared items.</summary>
    public const int DefaultMaxSharedBytes = 64 * 1024;

    /// <summary>The longest key, in characters.</summary>
    public const int MaxKeyLength = 128;

    /// <summary>The prefix of FrankenSPO's own item keys; an application item cannot use it, in any case.</summary>
    public const string ReservedPrefix = "spo.";

    /// <summary>Whether <paramref name="key"/> may name an application item.</summary>
    public static bool IsValidKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= MaxKeyLength && !key.StartsWith(ReservedPrefix, StringComparison.OrdinalIgnoreCase)
        && IsWellFormed(key);

    /// <summary>The number of elements of a set that can be shared, or null for a value that is not one.</summary>
    public static int? CountOfSet(object? value) => value switch
    {
        _ when AsSet<string>(value) is { } strings => strings.Count,
        _ when AsSet<Guid>(value) is { } guids => guids.Count,
        _ when AsSet<int>(value) is { } numbers => numbers.Count,
        _ => null,
    };

    // Each UTF-16 code unit needs at least one UTF-8 JSON byte. Bound the text before copying a set or encoding it.
    internal static bool SharedTextExceedsLimit(object? value, int limit)
    {
        if (value is string text)
            return text.Length > limit;
        if (AsSet<string>(value) is not { } strings)
            return false;

        foreach (var member in strings)
            if (member is not null && (limit -= member.Length) < 0)
                return true;
        return false;
    }

    /// <summary>Makes the wire form and the canonical value of a shared item.</summary>
    /// <returns>False for a type, comparer or content outside the closed set (a null, a null element, text that is not well-formed UTF-16).</returns>
    public static bool TryShare(string key, object? value, out SpoRemoteItem item, out object canonical)
    {
        SpoWireKind? scalar = value switch
        {
            bool => SpoWireKind.Boolean,
            int => SpoWireKind.Int32,
            long => SpoWireKind.Int64,
            decimal => SpoWireKind.Decimal,
            string text when IsWellFormed(text) => SpoWireKind.String,
            Guid => SpoWireKind.Guid,
            DateTimeOffset => SpoWireKind.DateTimeOffset,
            DateOnly => SpoWireKind.DateOnly,
            _ => null,
        };
        if (scalar is { } kind)
        {
            canonical = value!; // Safe: every scalar pattern above matches a non-null value only.
            item = new SpoRemoteItem { Key = key, Kind = kind, Set = false, Values = [SpoWireValue.From(canonical)] };
            return true;
        }
        if (AsSet<string>(value) is { } strings && strings.All(static s => s is not null && IsWellFormed(s)))
            return Share(key, SpoWireKind.String, strings.ToFrozenSet(StringComparer.Ordinal), out item, out canonical);
        if (AsSet<Guid>(value) is { } guids)
            return Share(key, SpoWireKind.Guid, guids.ToFrozenSet(), out item, out canonical);
        if (AsSet<int>(value) is { } numbers)
            return Share(key, SpoWireKind.Int32, numbers.ToFrozenSet(), out item, out canonical);
        item = null!; // Safe: the caller reads the outputs only when the method returns true.
        canonical = null!;
        return false;
    }

    /// <summary>The items of a session answer as a client keeps them; null or empty for none.</summary>
    /// <exception cref="SpoWireException">The list breaks a rule: too many, a bad or repeated key, a kind outside the set, a value of another form (SPO1200).</exception>
    public static Dictionary<string, object>? Decode(IReadOnlyList<SpoRemoteItem>? items)
    {
        if (items is null || items.Count == 0)
            return null;
        if (items.Count > MaxShared)
            throw SpoWireException.MessageInvalid();
        var decoded = new Dictionary<string, object>(items.Count, StringComparer.Ordinal);
        foreach (var item in items)
        {
            // The elements of a list are not checked for null by the JSON reader.
            if (item is null || !IsValidKey(item.Key) || item.Values is null || !decoded.TryAdd(item.Key, DecodeValue(item)))
                throw SpoWireException.MessageInvalid();
        }
        return decoded;
    }

    private static object DecodeValue(SpoRemoteItem item)
    {
        try
        {
            if (item.Set)
                return item.Kind switch
                {
                    SpoWireKind.String => SetOf<string>(item, StringComparer.Ordinal),
                    SpoWireKind.Guid => SetOf<Guid>(item, null),
                    SpoWireKind.Int32 => SetOf<int>(item, null),
                    _ => throw SpoWireException.MessageInvalid(),
                };
            var shared = item.Kind is SpoWireKind.Boolean or SpoWireKind.Int32 or SpoWireKind.Int64 or SpoWireKind.Decimal or SpoWireKind.String
                or SpoWireKind.Guid or SpoWireKind.DateTimeOffset or SpoWireKind.DateOnly;
            return shared && item.Values.Count == 1 ? Element(item, item.Values[0]) : throw SpoWireException.MessageInvalid();
        }
        catch (InvalidOperationException e)
        {
            // A value whose text cannot be read, for example a date with an unpaired surrogate escape.
            throw SpoWireException.MessageInvalid(e);
        }
    }

    // A row's text is read as it is stored, also when it is not Unicode. An item is never such a text: the server refuses to share one.
    private static object Element(SpoRemoteItem item, SpoWireValue value) =>
        value.ToClr(new SpoWireType(item.Kind, null, false)) is { } read && (read is not string text || IsWellFormed(text))
            ? read : throw SpoWireException.MessageInvalid();

    private static FrozenSet<T> SetOf<T>(SpoRemoteItem item, IEqualityComparer<T>? comparer)
    {
        var set = item.Values.Select(v => (T)Element(item, v)).ToFrozenSet(comparer);
        return set.Count == item.Values.Count ? set : throw SpoWireException.MessageInvalid();
    }

    private static bool Share<T>(string key, SpoWireKind kind, FrozenSet<T> set, out SpoRemoteItem item, out object canonical)
    {
        canonical = set;
        item = new SpoRemoteItem { Key = key, Kind = kind, Set = true, Values = [.. set.Select(static v => SpoWireValue.From(v))] };
        return true;
    }

    // Only the set types whose comparer can be seen, and only with the comparer both sides will use: another comparer would answer Contains differently
    // once the set is rebuilt, so the same rule would decide differently on the two sides.
    private static IReadOnlyCollection<T>? AsSet<T>(object? value)
    {
        (IReadOnlyCollection<T> Set, IEqualityComparer<T> Comparer)? seen = value switch
        {
            HashSet<T> hash => (hash, hash.Comparer),
            FrozenSet<T> frozen => (frozen, frozen.Comparer),
            ImmutableHashSet<T> immutable => (immutable, immutable.KeyComparer),
            _ => null,
        };
        if (seen is not { } found)
            return null;
        var ordinal = ReferenceEquals(found.Comparer, EqualityComparer<T>.Default)
            || (typeof(T) == typeof(string) && ReferenceEquals(found.Comparer, StringComparer.Ordinal));
        return ordinal ? found.Set : null;
    }

    private static bool IsWellFormed(string text)
    {
        var rest = text.AsSpan();
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out _, out var used) != System.Buffers.OperationStatus.Done)
                return false;
            rest = rest[used..];
        }
        return true;
    }
}
