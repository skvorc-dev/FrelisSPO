using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>What a remote ObjectSpace is opened with: the companies it works for and the usual ObjectSpace options (D-164, card P1.F26.10).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoMiddleTierObjectSpaceOptions
{
    /// <summary>
    /// The companies to work for, the current one first, each from the list the server's identity allows; empty outside company mode.
    /// The options take a read-only snapshot in the same order when assigned.
    /// </summary>
    /// <exception cref="ArgumentNullException">The assigned list is null.</exception>
    public IReadOnlyList<Guid> CompanyIds
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Count == 0 ? Array.Empty<Guid>() : Array.AsReadOnly(value.ToArray());
        }
    } = Array.Empty<Guid>();

    /// <summary>The ObjectSpace options. <see cref="SpoObjectSpaceOptions.Context"/> must be unset: the server decides the context.</summary>
    public SpoObjectSpaceOptions? ObjectSpace { get; init; }
}
