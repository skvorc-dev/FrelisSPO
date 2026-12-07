using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>One shared application item of the <c>session</c> answer (card P1.F26.45): a key, one of the closed kinds and its value or values.</summary>
/// <remarks>The client reads the kind and never a type name, so nothing polymorphic is deserialized (see <see cref="SpoRemoteItems"/> for the closed set).</remarks>
internal sealed record SpoRemoteItem
{
    public required string Key { get; init; }

    [JsonConverter(typeof(SpoWireEnumConverter<SpoWireKind>))]
    public required SpoWireKind Kind { get; init; }

    /// <summary>True for a set of values of <see cref="Kind"/>; false for exactly one value.</summary>
    public required bool Set { get; init; }

    public required IReadOnlyList<SpoWireValue> Values { get; init; }
}
