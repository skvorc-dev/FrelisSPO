namespace Frelis.SPO.Core.Model;

/// <summary>The model-wide settings of personal data (D-93), set with <see cref="SpoModelBuilder.UsePersonalData"/>.</summary>
/// <remarks>
/// <see cref="SubjectRequired"/> decides what a save does with a <c>[SpoGdpr]</c> value of an object that has no data subject
/// (SPO1335). Experimental (D-64).
/// </remarks>
public sealed class SpoPersonalDataOptions
{
    internal SpoPersonalDataOptions()
    {
    }

    internal bool IsSubjectRequired { get; private set; } = true;

    /// <summary>Whether every personal-data value needs a data subject when it is saved. True by default.</summary>
    /// <param name="required">False to allow personal data whose subject reference is empty.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// <b>With false, a value saved without a subject can never be erased for one person:</b> it is to be encrypted under a key that
    /// the tenant's unattributed values share, so no key can be destroyed for it alone. Keep true unless such data really exists.
    /// </remarks>
    public SpoPersonalDataOptions SubjectRequired(bool required)
    {
        IsSubjectRequired = required;
        return this;
    }
}
