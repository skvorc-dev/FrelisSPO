using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Audit;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Produces the deterministic canonical byte encoding of an audit entry and its value rows for SHA-256 hashing
/// (D-92, card P1.F15.12).
/// </summary>
/// <remarks>
/// <para><b>Canonical format (version 1):</b></para>
/// <list type="number">
/// <item><description>1 byte format version (<c>0x01</c>).</description></item>
/// <item><description>Entry fields in fixed order, each encoded as <c>0x00</c> for null or <c>0x01 || uint32_be(utf8_len) || utf8_bytes</c>:
/// <c>tenant_id</c> (null when not in tenant mode), <c>id</c>, <c>company_id</c>, <c>occurred_at</c> (ISO 8601 UTC <c>"O"</c>),
/// <c>actor_id</c>, <c>actor</c>, <c>on_behalf_id</c>, <c>on_behalf</c>, <c>kind</c> (decimal int),
/// <c>entity_id</c>, <c>entity_name</c>, <c>entity_key</c>, <c>row_version</c> (decimal long),
/// <c>related_entity_id</c>, <c>related_entity_key</c>, <c>transaction_id</c>, <c>correlation_id</c>,
/// <c>causation_id</c>, <c>reason</c>, <c>client_info</c>. (<c>seq</c> and <c>entry_hash</c> are excluded because
/// <c>seq</c> is assigned by the sealer and <c>entry_hash</c> is the hash output.)</description></item>
/// <item><description>4-byte big-endian count of value rows, followed by value rows sorted ascending by <c>field_number</c>.</description></item>
/// <item><description>Each value row: <c>int32_be(field_number)</c>, <c>field_name</c>, <c>int32_be(treatment)</c>,
/// <c>old_value</c>, <c>new_value</c>, <c>old_hint</c>, <c>new_hint</c>, <c>key_id</c> (all strings/Guids using the
/// same nullable length-prefixed UTF-8 encoding, with values exactly as stored including ciphertext).</description></item>
/// </list>
/// </remarks>
internal static class AuditCanonicalWriter
{
    internal const byte Version = AuditValueFormatter.FormatVersion;

    internal readonly record struct EntryInput(
        bool TenantMode,
        Guid TenantId,
        Guid Id,
        Guid? CompanyId,
        DateTime OccurredAtUtc,
        Guid? ActorId,
        string Actor,
        Guid? OnBehalfId,
        string? OnBehalf,
        SpoAuditKind Kind,
        Guid? EntityId,
        string? EntityName,
        string? EntityKey,
        long? RowVersion,
        Guid? RelatedEntityId,
        string? RelatedEntityKey,
        Guid TransactionId,
        string? CorrelationId,
        string? CausationId,
        string? Reason,
        string? ClientInfo);

    internal static byte[] Serialize(in EntryInput entry, IReadOnlyList<AuditValueRecord>? values)
    {
        using var stream = new MemoryStream(512);
        stream.WriteByte(Version);

        WriteGuid(stream, entry.TenantMode ? entry.TenantId : null);
        WriteGuid(stream, entry.Id);
        WriteGuid(stream, entry.CompanyId);
        WriteString(stream, FormatUtc(entry.OccurredAtUtc));
        WriteGuid(stream, entry.ActorId);
        WriteString(stream, entry.Actor);
        WriteGuid(stream, entry.OnBehalfId);
        WriteString(stream, entry.OnBehalf);
        WriteString(stream, ((int)entry.Kind).ToString(CultureInfo.InvariantCulture));
        WriteGuid(stream, entry.EntityId);
        WriteString(stream, entry.EntityName);
        WriteString(stream, entry.EntityKey);
        WriteString(stream, entry.RowVersion?.ToString(CultureInfo.InvariantCulture));
        WriteGuid(stream, entry.RelatedEntityId);
        WriteString(stream, entry.RelatedEntityKey);
        WriteGuid(stream, entry.TransactionId);
        WriteString(stream, entry.CorrelationId);
        WriteString(stream, entry.CausationId);
        WriteString(stream, entry.Reason);
        WriteString(stream, entry.ClientInfo);

        if (values is null || values.Count == 0)
        {
            WriteInt32(stream, 0);
        }
        else
        {
            var ordered = EnsureSorted(values);
            WriteInt32(stream, ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                var v = ordered[i];
                WriteInt32(stream, v.FieldNumber);
                WriteString(stream, v.FieldName);
                WriteInt32(stream, (int)v.Treatment);
                WriteString(stream, v.OldValue);
                WriteString(stream, v.NewValue);
                WriteString(stream, v.OldHint);
                WriteString(stream, v.NewHint);
                WriteGuid(stream, v.KeyId);
            }
        }

        return stream.ToArray();
    }

    private static IReadOnlyList<AuditValueRecord> EnsureSorted(IReadOnlyList<AuditValueRecord> values)
    {
        var sorted = true;
        for (var i = 1; i < values.Count; i++)
        {
            if (values[i - 1].FieldNumber > values[i].FieldNumber)
            {
                sorted = false;
                break;
            }
        }
        if (sorted)
            return values;
        var copy = new AuditValueRecord[values.Count];
        for (var i = 0; i < values.Count; i++)
            copy[i] = values[i];
        Array.Sort(copy, static (a, b) => a.FieldNumber.CompareTo(b.FieldNumber));
        return copy;
    }

    private static string FormatUtc(DateTime dt)
    {
        var utc = dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt.ToUniversalTime(), DateTimeKind.Utc);
        return utc.ToString("O", CultureInfo.InvariantCulture);
    }

    private static void WriteGuid(MemoryStream stream, Guid? value) =>
        WriteString(stream, value?.ToString("D"));

    private static void WriteString(MemoryStream stream, string? value)
    {
        if (value is null)
        {
            stream.WriteByte(0x00);
            return;
        }
        stream.WriteByte(0x01);
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(stream, bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void WriteInt32(MemoryStream stream, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, value);
        stream.Write(buf);
    }
}
