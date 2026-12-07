using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>
/// The values of the execution context a filter lambda may use (card P1.F10.6a): each member is a marker that becomes a named context
/// value of the filter, read from the ObjectSpace's <see cref="ObjectSpace.ISpoExecutionContext"/> when the filter is used.
/// </summary>
/// <remarks>
/// Use the members only inside the lambda of <c>SpoFilter.FromLambda</c>, for example <c>x =&gt; x.CreatedBy == SpoFilterContext.UserId</c>
/// or <c>x =&gt; SpoFilterContext.ActiveCompanyIds.Contains(x.Branch.Id)</c>. Read directly, every member throws
/// <see cref="InvalidOperationException"/>: they have no value outside a filter. A context value that is null when the filter is used
/// compares as null (<c>IS NULL</c> for <c>==</c>); an empty set matches nothing. Experimental (D-64).
/// </remarks>
public static class SpoFilterContext
{
    /// <summary>The user the work runs as (<see cref="ObjectSpace.ISpoExecutionContext.UserId"/>); compare it with a text field.</summary>
    /// <exception cref="InvalidOperationException">Always, when read outside a filter lambda.</exception>
    public static string? UserId => throw Marker();

    /// <summary>The Guid key of the user the work runs as, for a context sealed by the security service of a model with built-in users (card P1.F14.2); compare it with <c>CreatedById</c>.</summary>
    /// <remarks>It is null in an external-identity model, which has no user table and no id columns (D-177): use <see cref="UserId"/> with the text columns there.</remarks>
    /// <exception cref="InvalidOperationException">Always, when read outside a filter lambda.</exception>
    public static Guid? UserKey => throw Marker();

    /// <summary>The tenant of the work (<see cref="ObjectSpace.ISpoExecutionContext.TenantId"/>); compare it with a <see cref="Guid"/> field.</summary>
    /// <exception cref="InvalidOperationException">Always, when read outside a filter lambda.</exception>
    public static Guid? TenantId => throw Marker();

    /// <summary>The current company (<see cref="ObjectSpace.ISpoExecutionContext.CurrentCompanyId"/>); compare it with a <see cref="Guid"/> field.</summary>
    /// <exception cref="InvalidOperationException">Always, when read outside a filter lambda.</exception>
    public static Guid? CurrentCompanyId => throw Marker();

    /// <summary>The active companies (<see cref="ObjectSpace.ISpoExecutionContext.ActiveCompanyIds"/>); use <c>Contains</c> on it with a <see cref="Guid"/> field.</summary>
    /// <exception cref="InvalidOperationException">Always, when read outside a filter lambda.</exception>
    public static IReadOnlySet<Guid> ActiveCompanyIds => throw Marker();

    /// <summary>The roles of the user (<see cref="ObjectSpace.ISpoExecutionContext.Roles"/>); use <c>Contains</c> on it with a text field or a constant role name.</summary>
    /// <exception cref="InvalidOperationException">Always, when read outside a filter lambda.</exception>
    public static IReadOnlySet<string> Roles => throw Marker();

    /// <summary>An extra item of the context (<see cref="ObjectSpace.ISpoExecutionContext.TryGetItem{T}"/>), or null when it is missing or of another type.</summary>
    /// <typeparam name="T">The expected type of the value; it must be the type of the field it is compared with.</typeparam>
    /// <param name="key">The case-sensitive key; a constant. It is never part of SQL or of the filter's text.</param>
    /// <returns>Never returns: the member is a marker.</returns>
    /// <exception cref="InvalidOperationException">Always, when called outside a filter lambda.</exception>
    public static T? Item<T>(string key) => throw Marker();

    /// <summary>
    /// The tenant of each row, for a projection of a system ObjectSpace (<c>Select(x =&gt; new { SpoFilterContext.RowTenant, x.Name })</c>,
    /// card P1.F10.10): the hidden tenant column is selected in its place. Not a filter value: a filter lambda cannot use it.
    /// </summary>
    /// <remarks>Valid only directly in a projection over an entity of a model in tenant mode; anywhere else the query is not supported.</remarks>
    /// <exception cref="InvalidOperationException">Always, when read outside a projection.</exception>
    public static Guid RowTenant => throw Marker();

    /// <summary>
    /// The company of each row, for a grouped view over a company-owned entity (<c>GroupBy(x =&gt; new { CompanyId = SpoFilterContext.RowCompany, x.Year })</c>,
    /// card P1.F19.4): the hidden company column is grouped and projected in its place. Not a filter value.
    /// </summary>
    /// <remarks>Valid only inside a view definition over a company-owned entity; anywhere else the query is not supported. Experimental (D-64).</remarks>
    /// <exception cref="InvalidOperationException">Always, when read outside a view definition.</exception>
    public static Guid RowCompany => throw Marker();

    private static InvalidOperationException Marker() => new(AbstractionsMessages.FilterContextMarker);
}
