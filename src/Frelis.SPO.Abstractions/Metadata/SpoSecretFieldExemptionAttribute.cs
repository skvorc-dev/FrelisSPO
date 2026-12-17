namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Records a reviewed reason for exempting a persistent field from the secret-field exclusion requirement (SPO0201).</summary>
/// <remarks>This declaration does not change field access, export or audit behavior. Experimental (D-64).</remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoSecretFieldExemptionAttribute : Attribute
{
    /// <summary>Creates the exemption with a mandatory non-empty reason.</summary>
    public SpoSecretFieldExemptionAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>The reviewed reason for this exemption.</summary>
    public string Reason { get; }
}
