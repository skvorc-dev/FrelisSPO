using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>A query over the wire (D-164): entity id, filter, sort, paging, includes, projection and terminal; member paths as field numbers.</summary>
/// <remarks>
/// <para>A member path is the field numbers from the queried entity outwards, a reference's own field number for each hop. An include path is the
/// association end names (<see cref="Frelis.SPO.Abstractions.Metadata.AssociationMetadata.Name"/>) from the queried entity outwards.</para>
/// <para><see cref="Filter"/> is the versioned <c>SpoFilter</c> JSON of card P1.F18.5b, kept raw here and checked node by node on the server.</para>
/// </remarks>
internal sealed record SpoRemoteQuery
{
    public required Guid Entity { get; init; }

    public JsonElement? Filter { get; init; }

    public IReadOnlyList<SpoRemoteSort>? Sort { get; init; }

    public int? Skip { get; init; }

    public int? Take { get; init; }

    /// <summary>The signed keyset cursor of a previous page (<c>ToPageAfter</c>), opaque to the client.</summary>
    public string? After { get; init; }

    /// <summary>True for a keyset page (<c>ToPageAfter</c>), also the first, which has no <see cref="After"/>; the server then answers a continuation. Not part of the model fingerprint.</summary>
    public bool Keyset { get; init; }

    public IReadOnlyList<IReadOnlyList<string>>? Include { get; init; }

    /// <summary>Member-path projection: each entry is one path; the answer's <see cref="SpoRemoteRows.Values"/> holds one value per path.</summary>
    public IReadOnlyList<IReadOnlyList<int>>? Select { get; init; }

    /// <summary>Computed values parallel to <see cref="Select"/>; null entries keep the corresponding member path.</summary>
    public IReadOnlyList<JsonElement?>? SelectExpressions { get; init; }

    public bool IncludeDeleted { get; init; }

    public bool OnlyDeleted { get; init; }

    public bool ReadOnly { get; init; }

    public SpoRemoteTerminal Terminal { get; init; }

    /// <summary>The member path of <c>Sum</c>, <c>Min</c>, <c>Max</c> and <c>Average</c>.</summary>
    public IReadOnlyList<int>? TerminalPath { get; init; }
}

/// <summary>One sort key: a member path and its direction. The server appends the key as a tiebreak.</summary>
internal sealed record SpoRemoteSort
{
    public required IReadOnlyList<int> Path { get; init; }

    /// <summary>A bounded list of built-in scalar function names, from the innermost application out.</summary>
    public IReadOnlyList<string>? Functions { get; init; }

    /// <summary>A child-total sort uses an empty path and its checked expression instead of a field number.</summary>
    public JsonElement? Expression { get; init; }

    public bool Descending { get; init; }
}

/// <summary>How a query ends; the list forms go to <c>read</c>, the scalar forms to <c>scalar</c>.</summary>
[JsonConverter(typeof(SpoWireEnumConverter<SpoRemoteTerminal>))]
internal enum SpoRemoteTerminal
{
    List,
    First,
    FirstOrDefault,
    Single,
    SingleOrDefault,
    Count,
    LongCount,
    Any,
    Sum,
    Min,
    Max,
    Average,
}
