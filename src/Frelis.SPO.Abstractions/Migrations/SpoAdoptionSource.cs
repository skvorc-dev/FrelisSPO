namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>How a database proves it is at a baseline when an interim migrator keeps its own version table (D-68, MG-12).</summary>
/// <remarks>
/// A foreign version that is not in <see cref="BaselineVersions"/> (older: the interim migrator must finish first; newer: unknown
/// changes) fails closed with SPO1060. The foreign table is never written. Experimental (D-64).
/// </remarks>
public sealed class SpoAdoptionSource
{
    /// <summary>Creates the source.</summary>
    /// <param name="name">A short name recorded in the history as <c>name:version</c>.</param>
    /// <param name="foreignTable">The foreign version table's name, as the database has it (no application prefix); it must exist.</param>
    /// <param name="readVersion">Reads the foreign version as text, in FrankenSPO's transaction.</param>
    /// <param name="baselineVersions">The foreign versions that equal the baseline.</param>
    public SpoAdoptionSource(string name, string foreignTable, Func<ISpoAdoptionReader, string?> readVersion, IEnumerable<string> baselineVersions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(foreignTable);
        ArgumentNullException.ThrowIfNull(readVersion);
        ArgumentNullException.ThrowIfNull(baselineVersions);
        Name = name;
        ForeignTable = foreignTable;
        ReadVersion = readVersion;
        BaselineVersions = baselineVersions.ToArray();
        if (BaselineVersions.Count == 0)
            throw new ArgumentException("At least one foreign version must equal the baseline.", nameof(baselineVersions));
    }

    /// <summary>The name recorded in the history.</summary>
    public string Name { get; }

    /// <summary>The foreign version table.</summary>
    public string ForeignTable { get; }

    /// <summary>Reads the foreign version.</summary>
    public Func<ISpoAdoptionReader, string?> ReadVersion { get; }

    /// <summary>The foreign versions that equal the baseline.</summary>
    public IReadOnlyList<string> BaselineVersions { get; }
}
