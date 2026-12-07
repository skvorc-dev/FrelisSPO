namespace Frelis.SPO.Security;

/// <summary>Collects the roles an application defines in code (card P1.F14.3, D-89), inside <see cref="SpoSecurityOptions.Roles"/>.</summary>
/// <remarks>Experimental (D-64). Roles can be added in several calls of <c>Roles</c>; every name is unique over all of them.</remarks>
public sealed class SpoSecurityRolesBuilder
{
    private readonly List<SpoRoleDefinition> roles = [];

    internal SpoSecurityRolesBuilder()
    {
    }

    internal IReadOnlyList<SpoRoleDefinition> Roles => roles;

    /// <summary>Defines a role.</summary>
    /// <param name="name">The role's name, at most 250 characters; names are compared ordinally (upper and lower case differ).</param>
    /// <param name="implies">The name of one role this role implies, or null; more through <see cref="SpoRoleDefinition.Implies"/>.</param>
    /// <returns>The definition, to add more to it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public SpoRoleDefinition Add(string name, string? implies = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var definition = new SpoRoleDefinition(name);
        if (implies is not null)
            definition.Implies(implies);
        roles.Add(definition);
        return definition;
    }
}
