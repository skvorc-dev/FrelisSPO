using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Builds parameterized <c>spo_audit</c> row arrays from commit changes and execution contexts (D-92, card P1.F15.3).
/// </summary>
internal static class AuditEntryBuilder
{
    internal const string ReasonItemKey = "spo.audit.reason";
    internal const string CorrelationItemKey = "spo.audit.correlation";
    internal const string CausationItemKey = "spo.audit.causation_id";
    internal const string OnBehalfItemKey = "spo.audit.on_behalf";
    internal const string OnBehalfIdItemKey = "spo.audit.on_behalf_id";
    internal const string ClientInfoItemKey = "spo.audit.client_info";

    internal static SpoAuditKind MapOperation(SpoChangeOperation operation) => operation switch
    {
        SpoChangeOperation.Added => SpoAuditKind.Create,
        SpoChangeOperation.Updated => SpoAuditKind.Update,
        SpoChangeOperation.Deleted => SpoAuditKind.Delete,
        SpoChangeOperation.Restored => SpoAuditKind.Restore,
        SpoChangeOperation.Purged => SpoAuditKind.Purge,
        _ => SpoAuditKind.Update,
    };

    internal static string ActorOf(ISpoExecutionContext? context, string? systemReason)
    {
        if (context?.IsSystem == true || (context is null && !string.IsNullOrWhiteSpace(systemReason)))
            return Sanitize("system:" + (string.IsNullOrWhiteSpace(systemReason) ? "internal" : systemReason), AuditTables.ActorLength) ?? "system:internal";
        if (string.IsNullOrWhiteSpace(context?.UserId) || Sanitize(context.UserId, AuditTables.ActorLength) is not { } user)
            return "anonymous";
        // "system:" is how a system ObjectSpace is written; a user id that starts like it is marked as a user's.
        return user.TrimStart().StartsWith("system:", StringComparison.OrdinalIgnoreCase)
            ? Sanitize("user:" + user, AuditTables.ActorLength)!
            : user;
    }

    internal static string? ReasonOf(ISpoExecutionContext? context) =>
        context is not null && context.TryGetItem<string>(ReasonItemKey, out var value)
            ? Sanitize(value, AuditTables.ReasonLength)
            : null;

    internal static string? CorrelationOf(ISpoExecutionContext? context, Guid? blockCorrelationId)
    {
        if (context is not null && context.TryGetItem<string>(CorrelationItemKey, out var value))
            return Sanitize(value, AuditTables.CorrelationLength);
        return blockCorrelationId?.ToString("D");
    }

    internal static string? ClientInfoOf(ISpoExecutionContext? context, bool capture) =>
        capture && context is not null && context.TryGetItem<string>(ClientInfoItemKey, out var value)
            ? Sanitize(value, AuditTables.ClientInfoLength)
            : null;

    internal static string? CausationOf(ISpoExecutionContext? context) =>
        context is not null && context.TryGetItem<string>(CausationItemKey, out var value)
            ? Sanitize(value, AuditTables.CorrelationLength)
            : null;

    internal static (Guid? OnBehalfId, string? OnBehalf) OnBehalfOf(ISpoExecutionContext? context)
    {
        if (context is null)
            return (null, null);
        Guid? id = context.TryGetItem<Guid>(OnBehalfIdItemKey, out var gid) && gid != Guid.Empty ? gid : null;
        string? text = context.TryGetItem<string>(OnBehalfItemKey, out var raw) ? Sanitize(raw, AuditTables.ActorLength) : null;
        return (id, text);
    }

    internal static string? KeyTextOf(EntityInfo info, object entity)
    {
        if (info.KeyColumns.Count == 0)
            return null;
        if (info.KeyColumns.Count == 1)
            return FormatKeyPart(info.ColumnProperties[info.KeyColumns[0]].GetValue?.Invoke(entity));
        var parts = new string[info.KeyColumns.Count];
        for (var i = 0; i < info.KeyColumns.Count; i++)
            parts[i] = FormatKeyPart(info.ColumnProperties[info.KeyColumns[i]].GetValue?.Invoke(entity)) ?? string.Empty;
        return Truncate(string.Join('|', parts), AuditTables.EntityKeyLength);
    }

    /// <summary>The key text of a row from its key values (the first <paramref name="count"/> of <paramref name="values"/>), as <see cref="KeyTextOf(EntityInfo, object)"/> gives it for an object.</summary>
    internal static string? KeyTextOf(object?[] values, int count)
    {
        if (count == 0)
            return null;
        if (count == 1)
            return FormatKeyPart(values[0]);
        var parts = new string[count];
        for (var i = 0; i < count; i++)
            parts[i] = FormatKeyPart(values[i]) ?? string.Empty;
        return Truncate(string.Join('|', parts), AuditTables.EntityKeyLength);
    }

    /// <summary>Whether <paramref name="kind"/> is one a bulk statement writes. The kind is stored and hashed with the entry; no caller text can set it.</summary>
    internal static bool IsAuthenticationEvent(SpoAuditKind kind) =>
        kind is >= SpoAuditKind.SignIn and <= SpoAuditKind.SecondFactorReset;

    internal static bool IsBulk(SpoAuditKind kind) => kind is SpoAuditKind.BulkUpdate or SpoAuditKind.BulkDelete or SpoAuditKind.BulkPurge;

    internal const string RawWriteTablesPrefix = "raw-write: tables=";

    /// <summary>What follows the table list of a raw write reason.</summary>
    internal const string RawWriteTablesEnd = " rows=";

    /// <summary>
    /// The reason text of a <see cref="SpoAuditKind.RawWrite"/> entry (card P1.F22.4): the table names come first so a caller's reason, which comes last and is cut
    /// first when the text is too long, cannot change which tables the entry names.
    /// </summary>
    internal static string RawWriteReason(IReadOnlyList<string> tables, int rows, string hash, string? reason)
    {
        var text = RawWriteTablesPrefix + string.Join(',', tables) + RawWriteTablesEnd + rows.ToString(System.Globalization.CultureInfo.InvariantCulture) + " hash=" + hash;
        return string.IsNullOrWhiteSpace(reason) ? text : text + " reason=" + Sanitize(reason, 200);
    }

    /// <summary>The company reader's marker omits table names, count and the caller's reason.</summary>
    internal static string? RawWritePublicReason(string? reason)
    {
        if (reason is null || !reason.StartsWith(RawWriteTablesPrefix, StringComparison.Ordinal))
            return null;
        var countAt = reason.IndexOf(RawWriteTablesEnd, RawWriteTablesPrefix.Length, StringComparison.Ordinal);
        if (countAt < 0)
            return null;
        var countStart = countAt + RawWriteTablesEnd.Length;
        const string hashMarker = " hash=";
        var hashAt = reason.IndexOf(hashMarker, countStart, StringComparison.Ordinal);
        if (hashAt < 0 || !int.TryParse(reason.AsSpan(countStart, hashAt - countStart),
            System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _))
            return null;
        var hashStart = hashAt + hashMarker.Length;
        const int hashLength = 16;
        if (reason.Length < hashStart + hashLength || (reason.Length > hashStart + hashLength && reason[hashStart + hashLength] != ' '))
            return null;
        var hash = reason.AsSpan(hashStart, hashLength);
        foreach (var character in hash)
            if (!char.IsAsciiHexDigit(character))
                return null;
        return "raw-write: hash=" + hash.ToString();
    }

    /// <summary>
    /// The longest text before the caller's reason: the prefix, the table names, the row count (at most 11 characters) and the hash (16). A raw write whose
    /// tables do not fit is refused before any SQL, so the stored entry never loses a table name to the cut at <see cref="AuditTables.ReasonLength"/>.
    /// </summary>
    internal static bool RawWriteTablesFit(IReadOnlyList<string> tables)
    {
        var length = RawWriteTablesPrefix.Length + Math.Max(0, tables.Count - 1);
        foreach (var table in tables)
            length += table.Length;
        return length + RawWriteTablesEnd.Length + 11 + " hash=".Length + 16 <= AuditTables.ReasonLength;
    }

    /// <summary>
    /// Whether a <see cref="SpoAuditKind.RawWrite"/> entry, read from its reason, names <paramref name="table"/>. A text that has lost its end (no row count
    /// after the list: an entry cut by the limit of the reason) cannot prove which tables it named, so it counts for every table; any other text names none.
    /// </summary>
    internal static bool RawWriteNamesTable(string? reason, string table)
    {
        if (reason is null || !reason.StartsWith(RawWriteTablesPrefix, StringComparison.Ordinal))
            return false;
        var end = reason.IndexOf(RawWriteTablesEnd, RawWriteTablesPrefix.Length, StringComparison.Ordinal);
        if (end < 0)
            return true;
        return reason[RawWriteTablesPrefix.Length..end].Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(table, StringComparer.Ordinal);
    }

    /// <summary>The table names a <see cref="SpoAuditKind.RawWrite"/> entry names, read from its reason; empty for any other text or one that lost its end.</summary>
    internal static IReadOnlyList<string> RawWriteTables(string? reason)
    {
        if (reason is null || !reason.StartsWith(RawWriteTablesPrefix, StringComparison.Ordinal))
            return [];
        var end = reason.IndexOf(RawWriteTablesEnd, RawWriteTablesPrefix.Length, StringComparison.Ordinal);
        if (end < 0)
            return [];
        return reason[RawWriteTablesPrefix.Length..end].Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The "old value" marker of a value row a bulk statement wrote: the statement does not load the rows, so no old value exists. Also of a personal
    /// value whose row moved away from an erased person: the value is theirs and stays erased.</summary>
    internal const string OldNotRecorded = "not recorded";

    internal static object?[] BuildAdminRow(in AuditCanonicalWriter.EntryInput entry, bool companyMode)
    {
        var hash = AuditHasher.ComputeEntryHash(in entry, null);
        return BuildRow(entry.TenantMode, companyMode, entry.TenantId, entry.Id, entry.CompanyId,
            entry.OccurredAtUtc, entry.Actor, entry.Kind, entry.EntityId, entry.EntityName, entry.EntityKey, entry.RowVersion,
            hash, entry.TransactionId, entry.CorrelationId, entry.Reason, entry.ClientInfo, causationId: entry.CausationId);
    }

    /// <summary>Builds the column-ordered value array matching <see cref="AuditTables.AuditTable"/>.</summary>
    internal static object?[] BuildRow(
        bool tenantMode,
        bool companyMode,
        Guid tenantId,
        Guid id,
        Guid? companyId,
        DateTime occurredAtUtc,
        string actor,
        SpoAuditKind kind,
        Guid? entityId,
        string? entityName,
        string? entityKey,
        long? rowVersion,
        byte[] entryHash,
        Guid transactionId,
        string? correlationId,
        string? reason,
        string? clientInfo,
        Guid? onBehalfId = null,
        string? onBehalf = null,
        Guid? relatedEntityId = null,
        string? relatedEntityKey = null,
        string? causationId = null)
    {
        var values = new List<object?>(22);
        if (tenantMode)
            values.Add(tenantId);
        values.Add(id);
        if (companyMode)
            values.Add(companyId);
        values.Add(null); // seq (assigned by sealer)
        values.Add(occurredAtUtc);
        values.Add(null); // actor_id (Guid, populated when built-in user id is present)
        values.Add(actor);
        values.Add(onBehalfId);
        values.Add(onBehalf);
        values.Add((int)kind);
        values.Add(entityId);
        values.Add(Truncate(entityName, AuditTables.NameLength));
        values.Add(Truncate(entityKey, AuditTables.EntityKeyLength));
        values.Add(rowVersion);
        values.Add(relatedEntityId);
        values.Add(Truncate(relatedEntityKey, AuditTables.EntityKeyLength));
        values.Add(entryHash);
        values.Add(transactionId);
        values.Add(correlationId);
        values.Add(causationId);
        values.Add(reason);
        values.Add(clientInfo);
        return values.ToArray();
    }

    /// <summary>Builds the column-ordered value array matching <see cref="AuditTables.ValueTable"/>.</summary>
    internal static object?[] BuildValueRow(
        bool tenantMode,
        Guid tenantId,
        Guid valueId,
        Guid auditId,
        in AuditValueRecord record)
    {
        var values = new List<object?>(11);
        if (tenantMode)
            values.Add(tenantId);
        values.Add(valueId);
        values.Add(auditId);
        values.Add(record.FieldNumber);
        values.Add(Truncate(record.FieldName, AuditTables.NameLength));
        values.Add((int)record.Treatment);
        values.Add(record.OldValue);
        values.Add(record.NewValue);
        values.Add(Truncate(record.OldHint, AuditTables.HintLength));
        values.Add(Truncate(record.NewHint, AuditTables.HintLength));
        values.Add(record.KeyId);
        return values.ToArray();
    }

    /// <summary>Removes ASCII control characters (&lt; 0x20 and 0x7F) and truncates to <paramref name="maxLength"/>.</summary>
    internal static string? Sanitize(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var sb = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (var c in text)
        {
            if (c < 0x20 || c == 0x7F)
                continue;
            sb.Append(c);
            if (sb.Length == maxLength)
                break;
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    internal static string? FormatKeyPart(object? value) => value switch
    {
        null => null,
        Guid g => g.ToString("D"),
        string s => Truncate(s, AuditTables.EntityKeyLength),
        IFormattable f => Truncate(f.ToString(null, CultureInfo.InvariantCulture), AuditTables.EntityKeyLength),
        _ => Truncate(value.ToString(), AuditTables.EntityKeyLength),
    };

    private static string? Truncate(string? value, int maxLength) =>
        value is null ? null : value.Length <= maxLength ? value : value[..maxLength];
}
