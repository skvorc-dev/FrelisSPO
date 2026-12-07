using System.Collections.ObjectModel;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.Remote;

/// <summary>Builds the sealed execution context from an identity's values, the one way for the server and the client (D-164).</summary>
/// <remarks>
/// The client builds it from the session answer, the server from the mapped identity and the checked company selection. The application items are the
/// server hook's: on the client the shared ones only (card P1.F26.45).
/// </remarks>
internal static class SpoRemoteContext
{
    public static SpoExecutionContext Create(string userId, IReadOnlyCollection<string> roles, Guid? tenantId, IReadOnlyList<Guid> companies,
        IReadOnlyDictionary<string, object>? items = null) =>
        SpoExecutionContext.Create(b =>
        {
            b.UserId = userId;
            b.TenantId = tenantId;
            foreach (var role in roles)
                b.Roles.Add(role);
            if (companies.Count > 0)
                b.CurrentCompanyId = companies[0];
            foreach (var company in companies)
                b.ActiveCompanyIds.Add(company);
            foreach (var (key, value) in items ?? ReadOnlyDictionary<string, object>.Empty)
                b.SetItem(key, value);
        });
}
