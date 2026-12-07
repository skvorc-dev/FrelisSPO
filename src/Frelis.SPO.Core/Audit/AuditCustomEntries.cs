using System.Runtime.CompilerServices;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Validation, formatting, and pending-queue storage for application custom audit entries (D-92, card P1.F15.15).
/// Stored in a <see cref="ConditionalWeakTable{TKey, TValue}"/> so <see cref="SpoObjectSpace"/> adds zero instance fields.
/// </summary>
internal static class AuditCustomEntries
{
    internal const int MaxCodeLength = 128;
    internal const string CodeSeparator = " | ";

    internal readonly record struct PendingCustom(
        string Code,
        string? Message,
        Guid? EntityId,
        string? EntityName,
        string? EntityKey,
        Guid? CompanyId);

    private static readonly ConditionalWeakTable<SpoObjectSpace, List<PendingCustom>> PendingBySpace = new();

    internal static void ValidateCode(string code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > MaxCodeLength)
            throw new ArgumentException($"Custom audit code must be 1–{MaxCodeLength} characters of letters, digits, '.' or '-'.", nameof(code));
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            var ok = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c == '.'
                || c == '-';
            if (!ok)
                throw new ArgumentException($"Custom audit code '{code}' contains invalid character '{c}'. Only ASCII letters, digits, '.' and '-' are allowed.", nameof(code));
        }
    }

    internal static string FormatReason(string code, string? message)
    {
        var sanitized = AuditEntryBuilder.Sanitize(message, AuditTables.ReasonLength);
        if (string.IsNullOrEmpty(sanitized))
            return code;
        var combined = string.Concat(code, CodeSeparator, sanitized);
        return combined.Length <= AuditTables.ReasonLength ? combined : combined[..AuditTables.ReasonLength];
    }

    internal static void Enqueue(SpoObjectSpace space, in PendingCustom entry)
    {
        var list = PendingBySpace.GetOrCreateValue(space);
        list.Add(entry);
    }

    internal static bool HasPending(SpoObjectSpace space) =>
        PendingBySpace.TryGetValue(space, out var list) && list.Count > 0;

    internal static IReadOnlyList<PendingCustom>? Peek(SpoObjectSpace space) =>
        PendingBySpace.TryGetValue(space, out var list) && list.Count > 0 ? list : null;

    /// <summary>What was waiting for the next commit goes: the custom entries, and the reason and correlation id (card P1.F26.47).</summary>
    internal static void Clear(SpoObjectSpace space)
    {
        ClearEntries(space);
        space.ClearAuditTexts();
    }

    /// <summary>Only the custom entries, which a commit inside a transaction block has written; the block's commit is still to come.</summary>
    internal static void ClearEntries(SpoObjectSpace space)
    {
        if (PendingBySpace.TryGetValue(space, out var list))
            list.Clear();
    }
}
