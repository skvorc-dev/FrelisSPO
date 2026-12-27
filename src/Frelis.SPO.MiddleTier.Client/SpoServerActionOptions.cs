namespace Frelis.SPO.MiddleTier.Client;

/// <summary>How one named server action is called: its request ID and the companies it works for (D-164, card P1.F26.11).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoServerActionOptions
{
    /// <summary>The request ID, a UUIDv7; null makes a new one. Pass the ID of an earlier call to repeat it: the server answers the stored result
    /// instead of running the action again, for as long as it keeps its request log.</summary>
    public Guid? RequestId { get; init; }

    /// <summary>
    /// The companies to work for, the current one first, each from the list the server's identity allows; empty outside company mode.
    /// The options take a read-only snapshot in the same order when assigned.
    /// </summary>
    public IReadOnlyList<Guid> CompanyIds
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Count == 0 ? Array.Empty<Guid>() : Array.AsReadOnly(value.ToArray());
        }
    } = Array.Empty<Guid>();
}
