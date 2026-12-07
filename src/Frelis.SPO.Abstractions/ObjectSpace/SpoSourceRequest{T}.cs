using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a query over a non-persistent class asks its source for (card P1.F5b.11, D-184). Immutable.</summary>
/// <typeparam name="T">The non-persistent class.</typeparam>
/// <remarks>
/// The source applies <see cref="Filter"/>, <see cref="Sort"/>, <see cref="Skip"/> and <see cref="Take"/> itself, in that order, or refuses
/// with <see cref="Unsupported"/>: the library never filters, sorts or trims what a source returns. <see cref="Context"/> says who asks; the
/// library does not trust a source to enforce a restriction with it. Experimental (D-64).
/// </remarks>
public sealed record SpoSourceRequest<T> where T : SPOLiteObject
{
    private readonly SpoSourceServices<T> services;

    internal SpoSourceRequest(SpoSourceServices<T> services, ISpoExecutionContext context, SpoFilter? filter, IReadOnlyList<SpoSourceSort> sort, int? skip, int? take)
    {
        this.services = services;
        Context = context;
        Filter = filter;
        Sort = Array.AsReadOnly(sort.ToArray());
        Skip = skip;
        Take = take;
    }

    /// <summary>The conditions of the query, all of them; null when it has none.</summary>
    /// <remarks>A source that holds its objects in memory applies it with <see cref="ToPredicate"/>; one that asks another system translates it.</remarks>
    public SpoFilter? Filter { get; }

    /// <summary>The sort keys, the first one first; empty when the query has no order.</summary>
    public IReadOnlyList<SpoSourceSort> Sort { get; }

    /// <summary>How many objects to leave out after filtering and sorting; null for none.</summary>
    public int? Skip { get; }

    /// <summary>The most objects to return; null for all. Returning more is <c>SPO1323</c>.</summary>
    public int? Take { get; }

    /// <summary>The execution context of the calling ObjectSpace: the user, the tenant, the companies.</summary>
    public ISpoExecutionContext Context { get; }

    /// <summary>The check of one object against <see cref="Filter"/>, the same as <c>SpoFilter.ToPredicate</c>; true for every object without a filter.</summary>
    /// <returns>The check.</returns>
    public Func<T, bool> ToPredicate() => Filter is null ? static _ => true : services.Predicate(Filter, Context);

    /// <summary>
    /// A new instance of <typeparamref name="T"/> that belongs to no ObjectSpace yet, for the source to fill and return: <c>new</c> on an
    /// entity class is an analyzer error. Its <c>Id</c> must be set before it is returned.
    /// </summary>
    /// <returns>The instance.</returns>
    public T CreateItem() => services.CreateItem();

    /// <summary>The typed error a source throws for a request it cannot apply, for example a condition or a sort it has no way to express.</summary>
    /// <param name="what">The name of the operator or member that is not supported; never a value.</param>
    /// <returns>The <c>SPO1013</c> error to throw.</returns>
    public Exception Unsupported(string what)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        return services.Unsupported(what);
    }

    /// <summary>The shape of the request for diagnostics: no values and nothing of the context.</summary>
    /// <returns>The text.</returns>
    public override string ToString() => $"{typeof(T).Name}: filter {Filter?.ToString() ?? "none"}, {Sort.Count} sort keys, skip {Skip}, take {Take}";
}
