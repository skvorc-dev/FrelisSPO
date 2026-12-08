using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>The versioned canonical class and key carried in an object handle.</summary>
internal static class SpoObjectHandle
{
    private const string Prefix = "spo1.";
    private const int MaxChars = 1_048_576;
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    internal static bool Supports(EntityInfo? info) =>
        info is { IsReadable: true, IsContentStorage: false, IsNonPersistent: false };

    internal static bool IsTenantScoped(EntityInfo info) =>
        info.Table.TenantColumn is not null || info.Table.StoredTable?.TenantColumn is not null;

    internal static bool TryKeyOf(EntityInfo info, object entity, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SpoKeyValue? key)
    {
        if (!info.IsView)
            return info.TryKeyOf(entity, out key);

        // A view has a generated row reader and no entity accessors. Its base class exposes the materialized key.
        object? value = entity switch
        {
            SPOBaseView<Guid> view => view.Id,
            SPOBaseView<string> view => view.Id,
            SPOBaseView<int> view => view.Id,
            SPOBaseView<long> view => view.Id,
            _ => null,
        };
        key = value is null ? null : new SpoKeyValue(value);
        return key is not null;
    }

    internal static string Write(Guid entity, Guid? tenant, SpoKeyValue key)
    {
        var bytes = new ArrayBufferWriter<byte>();
        try
        {
            using var json = new Utf8JsonWriter(bytes);
            json.WriteStartArray();
            json.WriteStringValue(entity);
            if (tenant is { } tenantId)
                json.WriteStringValue(tenantId);
            else
                json.WriteNullValue();
            for (var i = 0; i < key.Count; i++)
            {
                var text = new SpoKeyValue(key.ValueAt(i)).ToKeyText();
                if (text.Length > MaxChars || text.Contains('\0'))
                    throw Invalid();
                _ = StrictUtf8.GetByteCount(text);
                json.WriteStringValue(text);
            }
            json.WriteEndArray();
        }
        catch (Exception failure) when (failure is SpoKeyTextException or EncoderFallbackException)
        {
            throw Invalid();
        }
        if (Base64Url.GetEncodedLength(bytes.WrittenCount) > MaxChars - Prefix.Length)
            throw Invalid();
        return Prefix + Base64Url.EncodeToString(bytes.WrittenSpan);
    }

    internal static (EntityInfo Info, Guid? Tenant, SpoKeyValue Key) Read(string? handle, Func<Guid, EntityInfo?> findEntity)
    {
        if (handle is null || handle.Length > MaxChars || !handle.StartsWith(Prefix, StringComparison.Ordinal))
            throw Invalid();
        var encoded = handle.AsSpan(Prefix.Length);
        if (encoded.IsEmpty)
            throw Invalid();
        var decoded = new byte[Base64Url.GetMaxDecodedLength(encoded.Length)];
        try
        {
            if (!Base64Url.TryDecodeFromChars(encoded, decoded, out var written))
                throw Invalid();
            using var json = JsonDocument.Parse(decoded.AsMemory(0, written), new JsonDocumentOptions { MaxDepth = 2 });
            var data = json.RootElement;
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() < 3 || data[0].ValueKind != JsonValueKind.String
                || !data[0].TryGetGuid(out var entity) || findEntity(entity) is not { } info || !Supports(info)
                || data.GetArrayLength() != info.KeyColumns.Count + 2)
                throw Invalid();
            var tenant = data[1].ValueKind switch
            {
                JsonValueKind.Null when !IsTenantScoped(info) => (Guid?)null,
                JsonValueKind.String when IsTenantScoped(info) && data[1].TryGetGuid(out var tenantId) => tenantId,
                _ => throw Invalid(),
            };

            var parts = new object[info.KeyColumns.Count];
            for (var i = 0; i < parts.Length; i++)
            {
                var part = data[i + 2];
                if (part.ValueKind != JsonValueKind.String || part.GetString() is not { } text)
                    throw Invalid();
                var type = info.PropertyAt(info.KeyColumns[i]).ClrType;
                parts[i] = SpoKeyValue.FromKeyText(text, type).ValueAt(0);
            }
            var key = new SpoKeyValue(parts.AsSpan());
            if (!string.Equals(handle, Write(entity, tenant, key), StringComparison.Ordinal))
                throw Invalid();
            return (info, tenant, key);
        }
        catch (Exception failure) when (failure is FormatException or JsonException or InvalidOperationException or SpoKeyTextException)
        {
            throw Invalid();
        }
    }

    internal static SpoObjectSpaceException Invalid() =>
        new(SpoObjectSpaceException.InvalidObjectHandle, CoreMessages.InvalidObjectHandle);
}
