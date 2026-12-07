namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a system ObjectSpace creation tells an <see cref="ISpoSystemObjectSpaceSink"/> (D-166, card P1.F10.20; experimental, D-64).</summary>
/// <remarks>It holds no tenant id, company id or row value: only where, how wide and why.</remarks>
public sealed class SpoSystemObjectSpaceCreation
{
    internal SpoSystemObjectSpaceCreation(string dataLayer, SpoSystemScopeKind scopeKind, string reason)
    {
        DataLayer = dataLayer;
        ScopeKind = scopeKind;
        Reason = reason;
    }

    /// <summary>The name of the data layer; the default layer is named <c>(default)</c>.</summary>
    public string DataLayer { get; }

    /// <summary>The kind of scope asked for.</summary>
    public SpoSystemScopeKind ScopeKind { get; }

    /// <summary>The reason as the factory cleaned it: control characters removed, trimmed, at most 200 characters.</summary>
    public string Reason { get; }
}
