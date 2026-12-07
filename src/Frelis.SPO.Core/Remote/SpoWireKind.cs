namespace Frelis.SPO.Core.Remote;

/// <summary>The wire form of a slot type (D-164, values table of the remote-access design).</summary>
/// <remarks>An enum travels as its underlying kind; <see cref="SpoWireType"/> keeps the enum type for decoding.</remarks>
internal enum SpoWireKind
{
    Boolean,
    Byte,
    SByte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    /// <summary>A JSON string, so a JavaScript client loses no precision.</summary>
    Int64,
    /// <summary>A JSON string, so a JavaScript client loses no precision.</summary>
    UInt64,
    /// <summary>A JSON number; <c>NaN</c> and the infinities as the strings <c>"NaN"</c>, <c>"Infinity"</c>, <c>"-Infinity"</c>.</summary>
    Single,
    /// <summary>As <see cref="Single"/>.</summary>
    Double,
    /// <summary>A JSON string in invariant culture with its scale, all 28 or 29 digits kept.</summary>
    Decimal,
    Char,
    String,
    /// <summary>A JSON string in the <c>D</c> form.</summary>
    Guid,
    /// <summary>ISO 8601 with its kind: <c>Z</c> for UTC, an offset for local, none for unspecified.</summary>
    DateTime,
    /// <summary>ISO 8601 with its offset.</summary>
    DateTimeOffset,
    /// <summary>ISO 8601 date, <c>yyyy-MM-dd</c>.</summary>
    DateOnly,
    /// <summary>ISO 8601 time, <c>HH:mm:ss.FFFFFFF</c>.</summary>
    TimeOnly,
    /// <summary>The invariant <c>c</c> form, <c>[-][d.]hh:mm:ss[.fffffff]</c>.</summary>
    TimeSpan,
    /// <summary>Base64.</summary>
    Binary,
}
