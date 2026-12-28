namespace Frelis.SPO.Security;

/// <summary>A complete editable data-role definition and its concurrency version.</summary>
public sealed record SpoRoleData
{
    /// <summary>The role key, or null for a new role.</summary>
    public Guid? Id { get; init; }

    /// <summary>The version of the stored role when it was read.</summary>
    public int Version { get; init; }

    /// <summary>The exact role name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Whether the role grants administrative rights.</summary>
    public bool IsAdministrative { get; init; }

    /// <summary>Whether the role comes from code and cannot be saved through this service.</summary>
    public bool IsCodeDefined { get; init; }

    /// <summary>Names of roles directly implied by this role.</summary>
    public IReadOnlyList<string> Implies { get => field; init => field = Freeze(value); } = [];

    /// <summary>Usable entity access rules.</summary>
    public IReadOnlyList<SpoRoleRule> Rules { get => field; init => field = Freeze(value); } = [];

    /// <summary>Usable field grants.</summary>
    public IReadOnlyList<SpoRoleField> Fields { get => field; init => field = Freeze(value); } = [];

    /// <summary>Usable named operation grants.</summary>
    public IReadOnlyList<string> Operations { get => field; init => field = Freeze(value); } = [];

    /// <summary>Diagnostics for unusable stored rows. Ignored when saving.</summary>
    public IReadOnlyList<SpoRoleProblem> Problems { get => field; init => field = Freeze(value); } = [];

    private static IReadOnlyList<T> Freeze<T>(IReadOnlyList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Array.AsReadOnly(values.ToArray());
    }
}
