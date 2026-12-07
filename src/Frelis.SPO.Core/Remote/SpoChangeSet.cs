using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>The body of the <c>commit</c> route: the request id and the entries (D-164, "Change set and answer").</summary>
/// <remarks>The request id equals the <c>Spo-Request</c> header; the server checks both (card P1.F26.9).</remarks>
internal sealed record SpoChangeSet
{
    public required Guid RequestId { get; init; }

    public required IReadOnlyList<SpoRemoteChange> Entries { get; init; }

    /// <summary>The reason the client gives this commit's audit entries (card P1.F26.47); absent for none. Text for the audit trail and nothing else.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AuditReason { get; init; }

    /// <summary>The correlation id the client gives this commit's audit entries; absent for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AuditCorrelationId { get; init; }
}

/// <summary>One change, told apart by <c>op</c>; an unknown or missing <c>op</c> is refused when the body is read.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(SpoChangeInsert), "insert")]
[JsonDerivedType(typeof(SpoChangeUpdate), "update")]
[JsonDerivedType(typeof(SpoChangeDelete), "delete")]
[JsonDerivedType(typeof(SpoChangeRestore), "restore")]
[JsonDerivedType(typeof(SpoChangeLink), "link")]
[JsonDerivedType(typeof(SpoChangeUnlink), "unlink")]
internal abstract record SpoRemoteChange
{
    public required Guid Entity { get; init; }

    public required SpoWireValue Key { get; init; }
}

/// <summary>A new row with every field the client set; the key is the application's or a Guid v7 the client filled.</summary>
internal sealed record SpoChangeInsert : SpoRemoteChange
{
    /// <summary>The company of a company-owned row, checked against the active companies.</summary>
    public Guid? Company { get; init; }

    /// <summary>For a new file: the token of the upload that holds its content (card P1.F5d.10).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Upload { get; init; }

    public required IReadOnlyList<SpoWireField> Fields { get; init; }
}

/// <summary>Changed fields of a saved row, with the version the client read.</summary>
internal sealed record SpoChangeUpdate : SpoRemoteChange
{
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public long? Version { get; init; }

    public required IReadOnlyList<SpoWireField> Fields { get; init; }
}

/// <summary>Delete a saved row, soft or hard as the model declares; a soft delete with the other fields the client changed on it, saved in the same update as locally (card P1.F26.28).</summary>
internal sealed record SpoChangeDelete : SpoRemoteChange
{
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public long? Version { get; init; }

    /// <summary>The changed fields of a soft-deleted row, or null when only the delete travels.</summary>
    public IReadOnlyList<SpoWireField>? Fields { get; init; }
}

/// <summary>Bring a soft-deleted row back, with the other fields the client changed on it, saved in the same update as locally (card P1.F26.24b).</summary>
internal sealed record SpoChangeRestore : SpoRemoteChange
{
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public long? Version { get; init; }

    /// <summary>The changed fields, or null when only the restore travels.</summary>
    public IReadOnlyList<SpoWireField>? Fields { get; init; }
}

/// <summary>Add a many-to-many link from the row to a target key.</summary>
internal sealed record SpoChangeLink : SpoRemoteChange
{
    public required string Association { get; init; }

    public required SpoWireValue Target { get; init; }
}

/// <summary>Remove a many-to-many link from the row to a target key.</summary>
internal sealed record SpoChangeUnlink : SpoRemoteChange
{
    public required string Association { get; init; }

    public required SpoWireValue Target { get; init; }
}
