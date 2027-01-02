using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Security;

/// <summary>
/// Registers Frelis SPO's security service and audit access adapter in a dependency-injection container alongside
/// <c>Frelis.SPO.Hosting</c> (D-85, D-89, D-92, card P1.F14.13).
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SecurityServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ISpoSecurity"/> (from the default data layer's <see cref="SpoModelDefinition"/> and
    /// <see cref="ISpoObjectSpaceFactory"/>) and <see cref="ISpoAuditAccess"/> (<see cref="SpoSecurity.CreateAuditAccess"/>) and the built-in user service (<see cref="ISpoUserService"/>).
    /// </summary>
    /// <param name="services">The service collection on which <c>AddSpo</c> registered the default data layer.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// The security seams (query filter, field access, write gate, change sink and context admission) are attached to the
    /// default data layer's model definition by <see cref="SpoSecurityModelBuilderExtensions.UseSecurity(SpoModelBuilder, Action{SpoSecurityOptions})"/>.
    /// </remarks>
    public static IServiceCollection AddSpoSecurity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISpoSecurity>(sp =>
            SpoSecurity.Create(sp.GetRequiredService<SpoModelDefinition>(), sp.GetRequiredService<ISpoObjectSpaceFactory>()));
        services.TryAddSingleton<ISpoRoleService>(sp =>
            SpoSecurity.CreateRoleService(sp.GetRequiredService<SpoModelDefinition>()));
        services.TryAddSingleton<ISpoSecurityStarter>(static sp => new SecurityStarter(sp));
        services.TryAddSingleton<ISpoUserService>(sp =>
            SpoSecurity.CreateUserService(sp.GetRequiredService<SpoModelDefinition>()));
        services.TryAddSingleton<ISpoAuditAccess>(sp =>
            SpoSecurity.CreateAuditAccess(sp.GetRequiredService<ISpoSecurity>()));
        return services;
    }

    private sealed class SecurityStarter(IServiceProvider services) : ISpoSecurityStarter
    {
        public void Start() => services.GetRequiredService<ISpoSecurity>();
    }
}
