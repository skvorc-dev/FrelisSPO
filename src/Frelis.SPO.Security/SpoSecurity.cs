using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Security;

/// <summary>Makes the security service of a model that called <c>UseSecurity</c> (D-149, D-177, card P1.F14.2).</summary>
public static class SpoSecurity
{
    /// <summary>Creates an audit access adapter that uses the security service's named permissions.</summary>
    /// <param name="security">The service that evaluates permissions for sealed contexts.</param>
    /// <returns>Audit access for the supplied security service.</returns>
    public static ISpoAuditAccess CreateAuditAccess(ISpoSecurity security) => new SecurityAuditAccess(security);

    /// <summary>Creates the user administration service for a built-in security model.</summary>
    /// <param name="definition">The model definition that created the supplied ObjectSpaces.</param>
    /// <returns>The user administration service for that model.</returns>
    public static ISpoUserService CreateUserService(SpoModelDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Options.ContextAdmission is not SecurityRealm realm)
            throw SpoSecurityException.NoSecurity();
        if (realm.IsExternal)
            throw SpoSecurityException.WrongMode(external: true);
        return new UserService(realm);
    }

    /// <summary>Creates the role administration service for a built-in or external identity model.</summary>
    /// <param name="definition">The model definition configured with <c>UseSecurity</c>.</param>
    public static ISpoRoleService CreateRoleService(SpoModelDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Options.ContextAdmission is not SecurityRealm realm)
            throw SpoSecurityException.NoSecurity();
        var model = new RuleModel(definition.Entities, definition.Views);
        model.SetCodeViewGrants(realm.CodeRoles);
        return new RoleService(realm, model, definition.Entities);
    }

    /// <summary>Makes the security service of the model <paramref name="definition"/> describes.</summary>
    /// <param name="definition">The definition of a model whose builder called <c>UseSecurity</c>; every model bound from it takes the contexts of this service.</param>
    /// <param name="factory">The ObjectSpace factory of the application. Required for built-in users, whose <see cref="ISpoSecurity.CreateContextAsync"/> reads them
    /// in a system ObjectSpace; unused with <c>ExternalIdentity()</c>, where it may be null.</param>
    /// <returns>The service; any number of calls for one definition give services that seal contexts the same models accept.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is null.</exception>
    /// <exception cref="SpoSecurityException">The definition has no <c>UseSecurity</c>, or the model has built-in users and <paramref name="factory"/> is null (SPO1299).</exception>
    /// <remarks>
    /// Experimental (D-64). Services made from two different builders are different: a context one of them sealed is refused by the models of the
    /// other (SPO1295). Without <c>UseSecurity</c> there is nothing to make: the model takes every context, as before.
    /// </remarks>
    public static ISpoSecurity Create(SpoModelDefinition definition, ISpoObjectSpaceFactory? factory = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Options.ContextAdmission is not SecurityRealm realm)
            throw SpoSecurityException.NoSecurity();
        if (!realm.IsExternal && factory is null)
            throw SpoSecurityException.FactoryRequired();
        var model = new RuleModel(definition.Entities, definition.Views);
        CodeRules.CheckAgainst(model, realm);
        model.SetCodeViewGrants(realm.CodeRoles);
        model.SetCodeProtectedFields(realm.CodeProtectedFields);
        // The state (cache, what is known of versions and stamps) belongs to the realm and the factory: services made again for the same pair share it.
        SecurityRuntime? runtime = null;
        if (factory is not null)
        {
            lock (realm)
            {
                runtime = realm.Runtime is { } existing && ReferenceEquals(existing.Factory, factory)
                    ? existing
                    : realm.Runtime = new SecurityRuntime(realm, factory, model, definition.Options.Trace, definition.Options.TimeProvider, definition.Options.TenantMode, definition.Options.CompanyMode);
            }
        }
        var service = new SecurityService(realm, definition.Options.TenantMode, definition.Options.CompanyMode, factory, definition.Options.Trace, model, runtime, definition);
        realm.Service = service;
        return service;
    }
}
