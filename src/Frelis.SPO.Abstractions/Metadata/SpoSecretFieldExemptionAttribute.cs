namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Records a reviewed reason for exempting a persistent field from the secret-field exclusion requirement (SPO0201).</summary>
/// <remarks>This declaration does not change field access, export or audit behavior. Experimental (D-64).</remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class SpoSecretFieldExemptionAttribute : Attribute
{
    /// <summary>Creates the exemption with a mandatory non-empty reason.</summary>
    public SpoSecretFieldExemptionAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>Exempts a named inherited field on the class where the security relevance is introduced.</summary>
    public SpoSecretFieldExemptionAttribute(string fieldName, string reason) : this(reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        FieldName = fieldName;
    }

    /// <summary>The inherited field named by a class-level exemption, or null for a property declaration.</summary>
    public string? FieldName { get; }

    /// <summary>The reviewed reason for this exemption.</summary>
    public string Reason { get; }
}
