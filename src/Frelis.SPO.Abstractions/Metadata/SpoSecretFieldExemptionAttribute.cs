namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Records a reviewed reason for exempting a persistent field from the secret-field exclusion requirement (SPO0201).</summary>
/// <remarks>This declaration does not change field access, export or audit behavior. Experimental (D-64).</remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class SpoSecretFieldExemptionAttribute : Attribute
{
    /// <summary>Creates the exemption with a mandatory non-empty reason.</summary>
    /// <param name="reason">The reviewed reason for the exemption.</param>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or consists only of whitespace.</exception>
    public SpoSecretFieldExemptionAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>Exempts a named inherited field on the class where the security relevance is introduced.</summary>
    /// <param name="fieldName">The inherited property named by the exemption.</param>
    /// <param name="reason">The reviewed reason for the exemption.</param>
    /// <exception cref="ArgumentNullException"><paramref name="fieldName"/> or <paramref name="reason"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="fieldName"/> or <paramref name="reason"/> is empty or consists only of whitespace.</exception>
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
