namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>The legal basis a field of personal data is processed on (D-94), as the model describes it.</summary>
/// <remarks>
/// A description for the record of processing and for exports: FrankenSPO does not judge whether the basis holds and it changes no behavior. Declared by
/// <see cref="SpoGdprAttribute.LegalBasis"/>. Experimental (D-64).
/// </remarks>
public enum SpoLegalBasis
{
    /// <summary>No basis is stated for the field.</summary>
    Unspecified = 0,

    /// <summary>The person agreed to the processing.</summary>
    Consent = 1,

    /// <summary>The processing is needed for a contract with the person.</summary>
    Contract = 2,

    /// <summary>The processing is needed to meet a legal duty.</summary>
    LegalObligation = 3,

    /// <summary>The processing protects someone's vital interests.</summary>
    VitalInterests = 4,

    /// <summary>The processing is needed for a task in the public interest.</summary>
    PublicTask = 5,

    /// <summary>The processing serves a legitimate interest of the operator or a third party.</summary>
    LegitimateInterests = 6,

    /// <summary>Another basis, which the operator documents elsewhere.</summary>
    Other = 7,
}
