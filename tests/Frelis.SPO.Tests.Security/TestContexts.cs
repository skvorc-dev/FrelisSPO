using System.Collections.Frozen;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Seals a context for a model without a user table behind it: the suites of the security tables need to open an ObjectSpace before any user
/// exists. It uses the package's internal constructor, so the context is as genuine as one the service issues.
/// </summary>
internal static class TestContexts
{
    internal static SpoSecurityContext Seal(SpoModel model, Guid? tenant = null, Guid? company = null, Guid? userKey = null) =>
        Seal(model.Definition!, tenant, company, userKey);

    internal static SpoSecurityContext Seal(SpoModelDefinition definition, Guid? tenant = null, Guid? company = null, Guid? userKey = null)
    {
        var realm = (SecurityRealm)definition.Options.ContextAdmission!;
        var key = userKey ?? Guid.CreateVersion7();
        var allowed = company is { } c ? new[] { c }.ToFrozenSet() : FrozenSet<Guid>.Empty;
        var handle = realm.IsExternal
            ? new SecurityContextHandle(realm, "u", null, null, tenant, allowed, FrozenSet<string>.Empty)
            : new SecurityContextHandle(realm, key.ToString("D"), key, Guid.CreateVersion7(), tenant, allowed, FrozenSet<string>.Empty);
        var context = new SpoSecurityContext(handle, null, FrozenSet<Guid>.Empty);
        return company is { } current ? context.WithCompany(current) : context;
    }
}
