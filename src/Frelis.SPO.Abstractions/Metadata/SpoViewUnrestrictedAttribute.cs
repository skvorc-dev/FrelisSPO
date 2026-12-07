namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>
/// Opts a read-only view out of row-filter and field-access rules (card P1.F19.4, D-100): the reason is logged at model activation.
/// </summary>
/// <remarks>
/// This attribute never lifts tenant or company isolation: hidden tenant and company columns are still emitted and filtered on every
/// view query. Experimental (D-64).
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoViewUnrestrictedAttribute : Attribute
{
    /// <summary>Creates the opt-out with a mandatory non-empty reason.</summary>
    /// <param name="reason">Why the view opts out of row and field rules; logged at activation.</param>
    public SpoViewUnrestrictedAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>The reason logged at activation.</summary>
    public string Reason { get; }
}
