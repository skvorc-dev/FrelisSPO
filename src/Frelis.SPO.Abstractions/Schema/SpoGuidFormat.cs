namespace Frelis.SPO.Abstractions.Schema;

/// <summary>How a <see cref="SpoStorageType.Guid"/> column is stored (D-50).</summary>
public enum SpoGuidFormat
{
    /// <summary>A 16-byte BLOB in big-endian order, so UUIDv7 keys sort by time (D-44). The default.</summary>
    BlobBigEndian,

    /// <summary>Lower-case text with hyphens, as <c>Guid.ToString("D")</c>; text order is then UUIDv7 time order.</summary>
    TextLower,
}
