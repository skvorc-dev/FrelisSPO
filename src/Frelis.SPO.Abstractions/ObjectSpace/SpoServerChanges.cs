namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// The provider-neutral set of values the server side of one commit changed (D-80), filtered by what the committing context may read.
/// </summary>
/// <remarks>
/// Built only when a sink is registered with <c>SpoDataLayerOptions.UseServerChangeSink</c>. One set per commit; for a transaction
/// block, one set for the whole block, with the entries of its commits in order. An object a block commits twice has two entries.
/// Experimental (D-64).
/// </remarks>
public sealed class SpoServerChanges
{
    internal SpoServerChanges(IReadOnlyList<SpoServerChangeEntry> entries) => Entries = entries;

    /// <summary>The entries, in save order.</summary>
    public IReadOnlyList<SpoServerChangeEntry> Entries { get; }
}
