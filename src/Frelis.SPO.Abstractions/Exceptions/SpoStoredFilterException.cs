using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a filter stored in the versioned JSON form (<c>filter.ToJson()</c>, card P1.F18.5b, SPO1238) no longer fits: it was
/// written by a newer version of the form than this library reads, or it names a field the entity no longer has as a usable stored field.
/// </summary>
/// <remarks>
/// A stored filter is the application's own data (a saved view, a row rule), so the message names the field, unlike
/// <see cref="SpoFilterSyntaxException"/> for input from outside. Only the versioned form raises it; the bare JSON tree and the text form
/// keep SPO1230. Nothing was queried.
/// </remarks>
public sealed class SpoStoredFilterException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1238";

    internal SpoStoredFilterException(int version, int supported)
        : base(AbstractionsMessages.FilterStoredVersion(version, supported)) => Version = version;

    internal SpoStoredFilterException(string field, string entity)
        : base(AbstractionsMessages.FilterStoredField(field, entity)) => Field = field;

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The version the filter was written with, when this library does not read it; otherwise null.</summary>
    public int? Version { get; }

    /// <summary>The stored field name the entity no longer has as a usable stored field; otherwise null.</summary>
    public string? Field { get; }
}
