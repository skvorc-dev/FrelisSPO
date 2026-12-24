namespace Frelis.SPO.Abstractions.Schema;

/// <summary>The stored formats a model chooses per CLR type (D-50). The defaults are the D-44 formats.</summary>
/// <remarks>
/// Chosen once with <c>SpoModelBuilder.UseStorageFormats</c> and applied to schema creation, CheckOnly, reads, writes and
/// queries alike. Comparison of entity values is by CLR value and does not depend on the format.
/// A format applies only where the provider has no native type for the value (D-153): on SQLite it chooses the stored form; on
/// PostgreSQL and SQL Server a <see cref="System.Guid"/>, a <see cref="System.DateTime"/>, a <see cref="System.DateTimeOffset"/>
/// and a <see cref="decimal"/> keep the native type whatever the format says, so one model configuration works on every provider.
/// The enum format applies on every provider.
/// </remarks>
public sealed class SpoStorageFormats
{
    /// <summary>How <see cref="Guid"/> values are stored; <see cref="SpoGuidFormat.BlobBigEndian"/> by default.</summary>
    public SpoGuidFormat Guid { get; init; } = SpoGuidFormat.BlobBigEndian;

    /// <summary>How <see cref="DateTimeOffset"/> values are stored; <see cref="SpoDateTimeOffsetFormat.TextRoundTrip"/> by default.</summary>
    public SpoDateTimeOffsetFormat DateTimeOffset { get; init; } = SpoDateTimeOffsetFormat.TextRoundTrip;

    /// <summary>How <see cref="DateTime"/> values are stored; <see cref="SpoDateTimeFormat.Ticks"/> by default.</summary>
    public SpoDateTimeFormat DateTime { get; init; } = SpoDateTimeFormat.Ticks;

    /// <summary>How enum values are stored; <see cref="SpoEnumFormat.Integer"/> by default.</summary>
    public SpoEnumFormat Enum { get; init; } = SpoEnumFormat.Integer;

    /// <summary>How <see cref="decimal"/> values are stored; <see cref="SpoDecimalFormat.Text"/> by default (D-67).</summary>
    public SpoDecimalFormat Decimal { get; init; } = SpoDecimalFormat.Text;

    /// <summary>Set for the schema of a provider whose database keeps decimals as numbers of its own, whatever <see cref="Decimal"/> says.</summary>
    internal bool NativeDecimals { get; init; }
}
