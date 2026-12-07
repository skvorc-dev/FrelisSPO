using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>The body of the <c>read</c> route: get, query, load or refresh, told apart by <c>kind</c> (D-164).</summary>
/// <remarks>An unknown or missing <c>kind</c> is refused when the body is read.</remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(SpoRemoteGet), "get")]
[JsonDerivedType(typeof(SpoRemoteQueryRead), "query")]
[JsonDerivedType(typeof(SpoRemoteLoad), "load")]
[JsonDerivedType(typeof(SpoRemoteRefresh), "refresh")]
internal abstract record SpoRemoteRead;

/// <summary>Get one row by key.</summary>
internal sealed record SpoRemoteGet : SpoRemoteRead
{
    public required Guid Entity { get; init; }

    public required SpoWireValue Key { get; init; }

    public bool IncludeDeleted { get; init; }
}

/// <summary>Run a query whose terminal is a list form.</summary>
internal sealed record SpoRemoteQueryRead : SpoRemoteRead
{
    public required SpoRemoteQuery Query { get; init; }
}

/// <summary>Load an association of owners named by key: references, collections or many-to-many links.</summary>
/// <remarks>Each owner is read under the caller's read filter first; a hidden owner answers as missing (card P1.F26.6).</remarks>
internal sealed record SpoRemoteLoad : SpoRemoteRead
{
    public required Guid Entity { get; init; }

    public required string Association { get; init; }

    public required IReadOnlyList<SpoWireValue> OwnerKeys { get; init; }

    public bool IncludeDeleted { get; init; }
}

/// <summary>Read the current rows of keys; a key whose row is gone or hidden comes back in <see cref="SpoRemoteRows.Gone"/>.</summary>
internal sealed record SpoRemoteRefresh : SpoRemoteRead
{
    public required Guid Entity { get; init; }

    public required IReadOnlyList<SpoWireValue> Keys { get; init; }
}

/// <summary>The body of the <c>scalar</c> route: a query whose terminal is <c>Count</c>, <c>LongCount</c>, <c>Any</c> or an aggregate.</summary>
internal sealed record SpoRemoteScalar
{
    public required SpoRemoteQuery Query { get; init; }
}

/// <summary>The answer of the <c>scalar</c> route: one value, decoded by the client with the type the terminal gives.</summary>
internal sealed record SpoRemoteScalarAnswer
{
    public required SpoWireValue Value { get; init; }
}
