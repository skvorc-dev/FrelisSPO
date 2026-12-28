namespace Frelis.SPO.MiddleTier.Client;

/// <summary>How one named server action is called: its request ID and the companies it works for (D-164, card P1.F26.11).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoServerActionOptions
{
    /// <summary>The request ID, a UUIDv7. Null generates a new ID.</summary>
    /// <remarks>
    /// To repeat a recorded action within the server's request log retention period, reuse its ID, action name, arguments,
    /// tenant, caller and ordered company selection. The server returns the stored result for that request.
    /// </remarks>
    public Guid? RequestId { get; init; }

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
}
