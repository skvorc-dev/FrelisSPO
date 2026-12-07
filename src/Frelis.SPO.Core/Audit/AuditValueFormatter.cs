using System.Globalization;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Formats property values into invariant text, mask hints, and size summaries for <c>spo_audit_value</c> (D-92, card P1.F15.4).
/// </summary>
internal static class AuditValueFormatter
{
    /// <summary>Canonical value-formatting version recorded in canonical hashes (P1.F15.12).</summary>
    internal const byte FormatVersion = 1;

    /// <summary>
    /// Formats a plain value as invariant text: numbers with <c>.</c>, dates in ISO 8601 UTC, enums by name,
    /// Guids in <c>"D"</c> form, booleans <c>true</c>/<c>false</c>. Returns null for null.
    /// </summary>
    internal static string? FormatPlain(object? value, PropertyMetadata property)
    {
        if (value is null)
            return null;

        return value switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            Guid g => g.ToString("D"),
            DateTime dt => ToUtcIso8601(dt),
            DateTimeOffset dto => dto.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("O", CultureInfo.InvariantCulture),
            TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
            Enum e => e.ToString(),
            byte[] bytes => FormatSize(bytes),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
    }

    /// <summary>
    /// Produces a safe mask hint for <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Mask"/>:
    /// <c>****</c> plus the last 4 characters when longer than 4 characters, <c>****</c> for shorter non-empty values, null for null/empty.
    /// </summary>
    internal static string? FormatMaskHint(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return null;
        if (plainText.Length <= 4)
            return "****";
        return string.Concat("****", plainText.AsSpan(plainText.Length - 4));
    }

    /// <summary>Formats the byte length of a binary value (for <c>SizeOnly</c>).</summary>
    internal static string? FormatSize(byte[]? bytes) =>
        bytes is null ? null : bytes.Length.ToString(CultureInfo.InvariantCulture);

    /// <summary>Formats the size and lowercase hex HMAC-SHA256 of a binary value (for <c>Hash</c>).</summary>
    internal static string? FormatSizeAndHmac(byte[]? bytes, string? hmacHex) =>
        bytes is null ? null : $"{bytes.Length.ToString(CultureInfo.InvariantCulture)}:{hmacHex}";

    /// <summary>Returns true when <paramref name="value"/> equals the CLR default of <paramref name="property"/>.</summary>
    internal static bool IsDefaultValue(object? value, PropertyMetadata property)
    {
        if (value is null)
            return true;
        if (value is string s)
            return s.Length == 0;
        if (value is byte[] bytes)
            return bytes.Length == 0;
        if (value is bool b)
            return !b;
        if (value is Guid g)
            return g == Guid.Empty;
        if (value is DateTime dt)
            return dt == default;
        if (value is DateTimeOffset dto)
            return dto == default;
        if (value is DateOnly d)
            return d == default;
        if (value is TimeOnly t)
            return t == default;
        if (value is TimeSpan ts)
            return ts == TimeSpan.Zero;
        if (value is decimal m)
            return m == 0m;
        if (value is double dbl)
            return dbl == 0d;
        if (value is float flt)
            return flt == 0f;
        if (value is int i)
            return i == 0;
        if (value is long l)
            return l == 0L;
        if (value is short sh)
            return sh == 0;
        if (value is byte by)
            return by == 0;
        if (value is sbyte sb)
            return sb == 0;
        if (value is uint ui)
            return ui == 0u;
        if (value is ulong ul)
            return ul == 0ul;
        if (value is ushort us)
            return us == 0;
        if (value is Enum)
            return Convert.ToInt64(value, CultureInfo.InvariantCulture) == 0L;
        return false;
    }

    private static string ToUtcIso8601(DateTime dt)
    {
        var utc = dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc),
        };
        return utc.ToString("O", CultureInfo.InvariantCulture);
    }

    /// <summary>Formats a stored value into its safe shown form for <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditValue"/> (card P1.F15.10).</summary>
    internal static string? FormatShown(Frelis.SPO.Abstractions.Audit.SpoAuditTreatment treatment, string? storedValue, string? hint)
    {
        if (storedValue is null && treatment != Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Exclude)
            return null;

        return treatment switch
        {
            Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Plain => storedValue,
            Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Personal => "[gdpr]",
            Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Confidential => "[privacy]",
            Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Mask => hint ?? "****",
            Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Exclude => "[excluded]",
            Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Hash => FormatHumanSize(ParseByteCountPrefix(storedValue), protectedSuffix: false),
            Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.SizeOnly => FormatHumanSize(ParseByteCountPrefix(storedValue), protectedSuffix: true),
            _ => storedValue,
        };
    }

    /// <summary>Parses a plain invariant-text audit value back to <paramref name="clrType"/> for <c>GetStateAt</c> / <c>Revert</c> (card P1.F15.11).</summary>
    internal static bool TryParsePlain(string? text, Type clrType, out object? value)
    {
        var underlying = Nullable.GetUnderlyingType(clrType);
        var target = underlying ?? clrType;

        if (text is null)
        {
            if (underlying is not null || !target.IsValueType)
            {
                value = null;
                return true;
            }
            // Non-nullable value type with null old value (e.g. Create's old value) → CLR default (trim-safe, no reflection).
            if (target == typeof(bool)) { value = false; return true; }
            if (target == typeof(Guid)) { value = Guid.Empty; return true; }
            if (target == typeof(int)) { value = 0; return true; }
            if (target == typeof(long)) { value = 0L; return true; }
            if (target == typeof(short)) { value = (short)0; return true; }
            if (target == typeof(byte)) { value = (byte)0; return true; }
            if (target == typeof(sbyte)) { value = (sbyte)0; return true; }
            if (target == typeof(uint)) { value = 0u; return true; }
            if (target == typeof(ulong)) { value = 0ul; return true; }
            if (target == typeof(ushort)) { value = (ushort)0; return true; }
            if (target == typeof(decimal)) { value = 0m; return true; }
            if (target == typeof(double)) { value = 0d; return true; }
            if (target == typeof(float)) { value = 0f; return true; }
            if (target == typeof(DateTime)) { value = default(DateTime); return true; }
            if (target == typeof(DateTimeOffset)) { value = default(DateTimeOffset); return true; }
            if (target == typeof(DateOnly)) { value = default(DateOnly); return true; }
            if (target == typeof(TimeOnly)) { value = default(TimeOnly); return true; }
            if (target == typeof(TimeSpan)) { value = TimeSpan.Zero; return true; }
            if (target.IsEnum) { value = Enum.ToObject(target, 0); return true; }
            value = null;
            return false;
        }

        if (target == typeof(string)) { value = text; return true; }
        if (target == typeof(bool))
        {
            if (bool.TryParse(text, out var b)) { value = b; return true; }
            value = null; return false;
        }
        if (target == typeof(Guid))
        {
            if (Guid.TryParse(text, out var g)) { value = g; return true; }
            value = null; return false;
        }
        if (target == typeof(int))
        {
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) { value = i; return true; }
            value = null; return false;
        }
        if (target == typeof(long))
        {
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) { value = l; return true; }
            value = null; return false;
        }
        if (target == typeof(short))
        {
            if (short.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) { value = s; return true; }
            value = null; return false;
        }
        if (target == typeof(byte))
        {
            if (byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var by)) { value = by; return true; }
            value = null; return false;
        }
        if (target == typeof(sbyte))
        {
            if (sbyte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sb)) { value = sb; return true; }
            value = null; return false;
        }
        if (target == typeof(uint))
        {
            if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ui)) { value = ui; return true; }
            value = null; return false;
        }
        if (target == typeof(ulong))
        {
            if (ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ul)) { value = ul; return true; }
            value = null; return false;
        }
        if (target == typeof(ushort))
        {
            if (ushort.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us)) { value = us; return true; }
            value = null; return false;
        }
        if (target == typeof(decimal))
        {
            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) { value = d; return true; }
            value = null; return false;
        }
        if (target == typeof(double))
        {
            if (double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var dbl)) { value = dbl; return true; }
            value = null; return false;
        }
        if (target == typeof(float))
        {
            if (float.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var flt)) { value = flt; return true; }
            value = null; return false;
        }
        if (target == typeof(DateTime))
        {
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)) { value = dt; return true; }
            value = null; return false;
        }
        if (target == typeof(DateTimeOffset))
        {
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)) { value = dto; return true; }
            value = null; return false;
        }
        if (target == typeof(DateOnly))
        {
            if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dOnly)) { value = dOnly; return true; }
            value = null; return false;
        }
        if (target == typeof(TimeOnly))
        {
            if (TimeOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var tOnly)) { value = tOnly; return true; }
            value = null; return false;
        }
        if (target == typeof(TimeSpan))
        {
            if (TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var ts)) { value = ts; return true; }
            value = null; return false;
        }
        if (target.IsEnum)
        {
            if (Enum.TryParse(target, text, ignoreCase: false, out var parsed)) { value = parsed; return true; }
            value = null; return false;
        }

        value = null;
        return false;
    }

    private static long ParseByteCountPrefix(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
            return 0;
        var colon = stored.IndexOf(':');
        var span = colon >= 0 ? stored.AsSpan(0, colon) : stored.AsSpan();
        return long.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private static string FormatHumanSize(long bytes, bool protectedSuffix)
    {
        var size = bytes >= 1024
            ? $"{(bytes / 1024).ToString(CultureInfo.InvariantCulture)} KB"
            : $"{bytes.ToString(CultureInfo.InvariantCulture)} B";
        return protectedSuffix ? $"[{size}, gdpr]" : $"[{size}]";
    }
}
