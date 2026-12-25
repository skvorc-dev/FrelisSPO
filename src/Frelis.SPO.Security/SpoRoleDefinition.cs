using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Security;

/// <summary>A role the application defines in code (card P1.F14.3, D-89): its name, whether it is administrative, the roles it implies and what it grants.</summary>
/// <remarks>
/// <para>Experimental (D-64). Made by <see cref="SpoSecurityRolesBuilder.Add"/>; the role is seeded into every tenant (<see cref="ISpoSecurity.SeedRolesAsync"/>)
/// and code wins over data from then on: the tenant's copy and its rules cannot be edited through data, and a changed definition replaces it at the next seeding.</para>
/// <para>It does not check anything itself: the whole set is checked when <c>UseSecurity</c> returns (blank, over-long or repeated names, an implied
/// role that is not defined in code, a cycle: <see cref="SpoSecurityException.RoleDefinitionInvalid"/>; an operation set that is empty, a named operation outside the grammar).
/// Whether a class or field named here belongs to the model is checked when <see cref="SpoSecurity.Create"/> reads the definition.</para>
/// </remarks>
public sealed class SpoRoleDefinition
{
    private readonly List<string> implied = [];
    private readonly List<CodeAccessRule> rules = [];
    private readonly List<CodeFieldGrant> fields = [];
    private readonly List<string> operations = [];

    internal SpoRoleDefinition(string name)
    {
        Name = name;
    }

    internal string Name { get; }

    internal bool IsAdministrative { get; private set; }

    internal IReadOnlyList<string> ImpliedNames => implied;

    internal IReadOnlyList<CodeAccessRule> Rules => rules;

    internal IReadOnlyList<CodeFieldGrant> Fields => fields;

    internal IReadOnlyList<string> NamedOperations => operations;

    /// <summary>Makes the role administrative: it holds every operation, field and named operation of its tenant (card P1.F14.4).</summary>
    /// <returns>This definition, to chain.</returns>
    public SpoRoleDefinition Administrative()
    {
        IsAdministrative = true;
        return this;
    }

    /// <summary>Makes the role imply other roles of the same code definition: whoever holds this role holds them too.</summary>
    /// <param name="roleNames">The names of the implied roles, as given to <see cref="SpoSecurityRolesBuilder.Add"/>.</param>
    /// <returns>This definition, to chain.</returns>
    public SpoRoleDefinition Implies(params string[] roleNames)
    {
        ArgumentNullException.ThrowIfNull(roleNames);
        implied.AddRange(roleNames);
        return this;
    }

    /// <summary>Grants operations on a class of rows, optionally only on the rows that match criteria (an access rule).</summary>
    /// <typeparam name="T">The entity class; a rule on a base class applies to its derived classes.</typeparam>
    /// <param name="operations">What the rule grants; not <see cref="SpoOperations.None"/>.</param>
    /// <param name="criteria">The rows the rule is about, or null for every row. It is stored as the versioned JSON form of a filter, so it may use context values by name.</param>
    /// <returns>This definition, to chain.</returns>
    /// <remarks>A rule only grants; there are no deny rules. Rules with criteria are evaluated by the query and write cards (P1.F14.5 to P1.F14.7).</remarks>
    /// <exception cref="SpoSecurityException">The criteria cannot be written as a stored filter (a lambda the filter form cannot express).</exception>
    public SpoRoleDefinition Allow<T>(SpoOperations operations, Expression<Func<T, bool>>? criteria = null)
        where T : SPOLiteObject
    {
        rules.Add(new CodeAccessRule(typeof(T), operations, Stored(criteria)));
        return this;
    }

    /// <summary>Grants reading a database view, optionally only its rows that match criteria.</summary>
    /// <typeparam name="TView">The view class.</typeparam>
    /// <param name="criteria">The rows of the view the rule is about, or null for every row. It is stored like the criteria of <see cref="Allow{T}"/>.</param>
    /// <returns>This definition, to chain.</returns>
    /// <remarks>
    /// <para>Experimental. A view can only be read, and it takes no member grants: its fields follow the fields of its sources. The grant never shows
    /// more than the sources allow, so a view without <c>[SpoViewFilter]</c> or <c>[SpoViewUnrestricted]</c> shows rows only when the role holder
    /// may read every row of every class the view reads, and the criteria here narrow those rows.</para>
    /// <para>Checked at <see cref="SpoSecurity.Create"/>: the class is a view of the model; a <c>[SpoViewUnrestricted]</c> view takes no criteria,
    /// because they would not be applied; a view that exists in the database already can be granted only when it declares one of the two attributes.</para>
    /// </remarks>
    /// <exception cref="SpoSecurityException">The criteria cannot be written as a stored filter.</exception>
    public SpoRoleDefinition AllowView<TView>(Expression<Func<TView, bool>>? criteria = null)
        where TView : class
    {
        rules.Add(new CodeAccessRule(typeof(TView), SpoOperations.Read, Stored(criteria), IsView: true));
        return this;
    }

    private string? Stored<T>(Expression<Func<T, bool>>? criteria)
        where T : class
    {
        if (criteria is null)
            return null;
        try
        {
            return SpoFilter.FromLambda(criteria).ToJson();
        }
        catch (Exception error) when (error is SpoQueryNotSupportedException or ArgumentException or NotSupportedException)
        {
            throw SpoSecurityException.InvalidRoleDefinition(Resources.SecurityMessages.RuleCriteriaNotStorable(Name, typeof(T).Name));
        }
    }

    /// <summary>Grants read or write on one protected field for the whole class (a member grant).</summary>
    /// <typeparam name="T">The entity class that declares the field, or a class below it.</typeparam>
    /// <param name="field">The field, as <c>e =&gt; e.Salary</c>.</param>
    /// <param name="access"><see cref="SpoOperations.Read"/>, <see cref="SpoOperations.Write"/> or both.</param>
    /// <returns>This definition, to chain.</returns>
    /// <remarks>A member grant has no criteria. It matters only for a field that is protected (<see cref="SpoSecurityOptions.ProtectField{T}"/> or a stored row).</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="field"/> is not a plain property of the class.</exception>
    public SpoRoleDefinition AllowField<T>(Expression<Func<T, object?>> field, SpoOperations access = SpoOperations.Read)
        where T : SPOLiteObject
    {
        fields.Add(new CodeFieldGrant(typeof(T), FieldSelector.NameOf(field), access));
        return this;
    }

    /// <summary>Grants a named operation such as <c>invoices.post</c>.</summary>
    /// <param name="name">At most 128 characters from <c>a-z 0-9 . _ -</c>; checked when <c>UseSecurity</c> returns.</param>
    /// <returns>This definition, to chain.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public SpoRoleDefinition AllowOperation(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        operations.Add(name);
        return this;
    }
}
