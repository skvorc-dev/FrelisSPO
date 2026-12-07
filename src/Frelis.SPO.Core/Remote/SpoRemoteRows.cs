using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>One row on the wire: key, version, concrete entity id, company and the granted fields (D-164).</summary>
/// <remarks>
/// In a read row (and a row a commit answer reports as created) a field absent from <see cref="Fields"/> is not granted for read: the client marks its
/// slot so that reading it throws <c>SPO1169</c>. A saved entry's row of a commit answer carries only what the server set, so there an absent field is
/// unchanged and only <see cref="Withheld"/> says which fields the caller may not read (card P1.F26.21).
/// </remarks>
internal sealed record SpoRemoteRow
{
    /// <summary>The concrete entity id where it differs from the entity read (hierarchies), and in rows a commit answer reports as created.</summary>
    public Guid? Entity { get; init; }

    public required SpoWireValue Key { get; init; }

    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public long? Version { get; init; }

    public Guid? Company { get; init; }

    public required IReadOnlyList<SpoWireField> Fields { get; init; }

    /// <summary>
    /// The field numbers of the row the caller may not read and the server holds a value for (card P1.F26.21): never among <see cref="Fields"/>; null
    /// when there is none. The client marks each slot not granted (<c>SPO1169</c>) instead of keeping the value it had.
    /// </summary>
    public IReadOnlyList<int>? Withheld { get; init; }
}

/// <summary>The answer of the <c>read</c> route (D-164).</summary>
internal sealed record SpoRemoteRows
{
    public IReadOnlyList<SpoRemoteRow> Rows { get; init; } = [];

    /// <summary>Rows of the query's include paths, per path.</summary>
    public IReadOnlyList<SpoRemoteIncluded>? Included { get; init; }

    /// <summary>The pairs of a many-to-many load, each <c>[ownerKey, targetKey]</c>.</summary>
    public IReadOnlyList<IReadOnlyList<SpoWireValue>>? Links { get; init; }

    /// <summary>Keys of a refresh whose rows are gone or hidden; the two are not told apart.</summary>
    public IReadOnlyList<SpoWireValue>? Gone { get; init; }

    /// <summary>Projection results: one entry per result, one value per projected path, in the order of <see cref="SpoRemoteQuery.Select"/>.</summary>
    public IReadOnlyList<IReadOnlyList<SpoWireValue>>? Values { get; init; }

    /// <summary>The signed cursor of the next page, or null on the last page.</summary>
    public string? Continuation { get; init; }
}

/// <summary>The rows of one include path.</summary>
internal sealed record SpoRemoteIncluded
{
    public required IReadOnlyList<string> Path { get; init; }

    public required IReadOnlyList<SpoRemoteRow> Rows { get; init; }

    /// <summary>The link pairs where the path's last hop is many-to-many.</summary>
    public IReadOnlyList<IReadOnlyList<SpoWireValue>>? Links { get; init; }
}
