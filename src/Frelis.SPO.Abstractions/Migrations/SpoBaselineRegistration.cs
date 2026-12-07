namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>The point at which an existing database is taken over by migrations: the stream's schema snapshot at one version (D-68, MG-12).</summary>
/// <remarks>
/// Registered with <c>SpoModelBuilder.UseBaseline</c>. A database that has tables but no history is checked against the snapshot
/// (the <c>CheckOnly</c> rules) and, if it matches, adopted at <see cref="Version"/>; migrations after it are then applied. A fresh
/// database is created from the model as always and the baseline changes nothing. Experimental (D-64).
/// </remarks>
public sealed class SpoBaselineRegistration
{
    /// <summary>Creates the registration.</summary>
    /// <param name="stream">The stream ID.</param>
    /// <param name="version">The positive version of the stream the snapshot describes.</param>
    /// <param name="name">A name for messages and the history.</param>
    /// <param name="snapshot">The stream's schema snapshot at that version, as canonical JSON.</param>
    /// <param name="source">How the database proves it is at the baseline; null decides by the structure check alone.</param>
    public SpoBaselineRegistration(string stream, long version, string name, string snapshot, SpoAdoptionSource? source = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot);
        Stream = stream;
        Version = version;
        Name = name;
        Snapshot = snapshot;
        Source = source;
    }

    /// <summary>The stream ID.</summary>
    public string Stream { get; }

    /// <summary>The version the snapshot describes.</summary>
    public long Version { get; }

    /// <summary>The baseline's name.</summary>
    public string Name { get; }

    /// <summary>The snapshot as canonical JSON.</summary>
    public string Snapshot { get; }

    /// <summary>The adoption source, or null.</summary>
    public SpoAdoptionSource? Source { get; }
}
