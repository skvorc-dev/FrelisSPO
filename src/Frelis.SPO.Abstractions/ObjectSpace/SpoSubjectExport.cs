using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// A snapshot-consistent export of one data subject's personal data (D-94, card P1.F17.3b; experimental, D-64).
/// Call <see cref="WriteJsonAsync(Stream, CancellationToken)"/> or <see cref="WriteJson(Stream)"/> to serialize the versioned JSON form.
/// </summary>
public sealed class SpoSubjectExport
{
    private readonly Func<Stream, CancellationToken, Task> writeAsync;
    private readonly Action<Stream> writeSync;

    internal SpoSubjectExport(
        string entityName,
        SpoKeyValue key,
        DateTimeOffset exportedAt,
        bool isErased,
        int rowCount,
        int linkCount,
        int referenceCount,
        Func<Stream, CancellationToken, Task> writeAsync,
        Action<Stream> writeSync)
    {
        EntityName = entityName;
        Key = key;
        ExportedAt = exportedAt;
        IsErased = isErased;
        RowCount = rowCount;
        LinkCount = linkCount;
        ReferenceCount = referenceCount;
        this.writeAsync = writeAsync;
        this.writeSync = writeSync;
    }

    /// <summary>The CLR name of the data subject's concrete entity class.</summary>
    public string EntityName { get; }

    /// <summary>The primary key of the exported data subject.</summary>
    public SpoKeyValue Key { get; }

    /// <summary>The UTC timestamp when the export snapshot was captured.</summary>
    public DateTimeOffset ExportedAt { get; }

    /// <summary>True when the data subject's personal keys have been destroyed.</summary>
    public bool IsErased { get; }

    /// <summary>The total number of rows included in the export (subject row plus related rows).</summary>
    public int RowCount { get; }

    /// <summary>The number of many-to-many link rows included in the export.</summary>
    public int LinkCount { get; }

    /// <summary>The number of incoming non-subject references included in the export.</summary>
    public int ReferenceCount { get; }

    /// <summary>Writes the export in the versioned UTF-8 JSON form (without BOM) to <paramref name="stream"/> asynchronously.</summary>
    /// <param name="stream">A writable destination stream.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public Task WriteJsonAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite)
            throw new ArgumentException("The destination stream must be writable.", nameof(stream));
        return writeAsync(stream, cancellationToken);
    }

    /// <summary>Writes the export in the versioned UTF-8 JSON form (without BOM) to <paramref name="stream"/>.</summary>
    /// <param name="stream">A writable destination stream.</param>
    public void WriteJson(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite)
            throw new ArgumentException("The destination stream must be writable.", nameof(stream));
        writeSync(stream);
    }
}
