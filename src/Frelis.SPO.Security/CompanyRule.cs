using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The one rule of the company columns of the security tables: no company value without company mode.</summary>
/// <remarks>
/// It asks the model of the ObjectSpace (card P1.F14.4), not the execution context: a system ObjectSpace has no current company and used to look like a model without
/// company mode, so onboarding could not write the companies of a user. An ObjectSpace that is not the data layer's own cannot be asked; the value is refused then (fail closed).
/// </remarks>
internal static class CompanyRule
{
    internal static void Check(SpoSavingContext save, Guid company)
    {
        if (company != Guid.Empty && save.Space is not SpoObjectSpace { Model.CompanyMode: true })
            save.Reject(SpoSecurityException.CompanyWithoutCompanyMode, SecurityMessages.CompanyWithoutCompanyMode, nameof(SpoUserRole.Company));
    }
}
