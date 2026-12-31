using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Abstractions.Entities;
using System.Linq.Expressions;
using System.Reflection;

// P1.F5.1 (D-81): every async terminal takes an optional token; the overloads differ in a required parameter, so no call is ambiguous.
#pragma warning disable RS0026, RS0027 // the ToPage overloads differ in a required parameter (totals), so no call is ambiguous

namespace Frelis.SPO.Core.Query;

/// <summary>Runs a query asynchronously; implemented by the ObjectSpace's queryable.</summary>
internal interface ISpoQuerySource<T>
{
    Task<List<T>> ToListAsync(CancellationToken cancellationToken);

    Task<TResult> ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken);
}

/// <summary>Extensions for queries returned by <c>ISpoObjectSpace.Query</c>.</summary>
public static class SpoQueryableExtensions
{
    /// <summary>Loads a navigation with the query: one extra statement for the path, run when the query runs (D-63).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the navigation.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="navigation">The navigation property, for example <c>o =&gt; o.Customer</c>: a reference or an inverse reference.</param>
    /// <returns>The query, which <see cref="ThenInclude{T, TPrevious, TNext}(ISpoIncludableQueryable{T, TPrevious}, Expression{Func{TPrevious, TNext}})"/> can extend.</returns>
    /// <remarks>
    /// A reference, an inverse reference or a collection. Children are found by the child's foreign-key fields and hidden when soft-deleted
    /// unless the query uses <see cref="IncludeDeleted{T}"/>; a loaded collection is a read-only snapshot.
    /// Entity queries only: after <c>Select</c> or <c>Join</c> it fails with <c>SPO1013</c>, as does a property that is not a navigation.
    /// Loaded rows go through the identity map, so a tracked instance keeps its in-memory values. A reference whose foreign key is NULL
    /// is loaded as null, and a soft-deleted target is loaded.
    /// </remarks>
    public static ISpoIncludableQueryable<T, TProperty> Include<T, TProperty>(this IQueryable<T> source, Expression<Func<T, TProperty>> navigation)
        where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(navigation);
        var call = Expression.Call(null, IncludeOf<T, TProperty>.Method, source.Expression, Expression.Quote(navigation));
        return new IncludableQueryable<T, TProperty>(source.Provider.CreateQuery<T>(call));
    }

    /// <summary>Loads a reference of the entity loaded by the previous <c>Include</c> or <c>ThenInclude</c>: one more statement.</summary>
    /// <typeparam name="T">The entity type of the query.</typeparam>
    /// <typeparam name="TPrevious">The type of the navigation loaded just before.</typeparam>
    /// <typeparam name="TNext">The type of the next navigation.</typeparam>
    /// <param name="source">The result of <c>Include</c> or <c>ThenInclude</c>.</param>
    /// <param name="navigation">The next navigation property of the previous target.</param>
    /// <returns>The query, which can be extended again.</returns>
    public static ISpoIncludableQueryable<T, TNext> ThenInclude<T, TPrevious, TNext>(
        this ISpoIncludableQueryable<T, TPrevious> source, Expression<Func<TPrevious, TNext>> navigation)
        where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(navigation);
        var call = Expression.Call(null, ThenIncludeOf<T, TPrevious, TNext>.Reference, source.Expression, Expression.Quote(navigation));
        return new IncludableQueryable<T, TNext>(source.Provider.CreateQuery<T>(call));
    }

    /// <summary>Loads a navigation of each element of the collection loaded by the previous <c>Include</c> or <c>ThenInclude</c>: one more statement.</summary>
    /// <typeparam name="T">The entity type of the query.</typeparam>
    /// <typeparam name="TPrevious">The element type of the collection loaded just before.</typeparam>
    /// <typeparam name="TNext">The type of the next navigation.</typeparam>
    /// <param name="source">The result of <c>Include</c> or <c>ThenInclude</c> of a collection.</param>
    /// <param name="navigation">The next navigation property of the collection's element type.</param>
    /// <returns>The query, which can be extended again.</returns>
    public static ISpoIncludableQueryable<T, TNext> ThenInclude<T, TPrevious, TNext>(
        this ISpoIncludableQueryable<T, IReadOnlyList<TPrevious>> source, Expression<Func<TPrevious, TNext>> navigation)
        where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(navigation);
        var call = Expression.Call(null, ThenIncludeOf<T, TPrevious, TNext>.Collection, source.Expression, Expression.Quote(navigation));
        return new IncludableQueryable<T, TNext>(source.Provider.CreateQuery<T>(call));
    }

    /// <summary>
    /// Changes every row the query selects with one statement, at once, without loading them (D-137, card P1.F22.1). Returns the number of rows changed.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>: <c>Where</c>, <c>IncludeDeleted</c>, <c>OnlyDeleted</c> and <c>IgnoreFilter</c> only.</param>
    /// <param name="set">The assignments: <c>s =&gt; s.Set(x =&gt; x.Name, "n").Set(x =&gt; x.Amount, x =&gt; x.Amount + 1)</c>.</param>
    /// <returns>The number of rows changed.</returns>
    /// <remarks>
    /// <b>Tracked objects are not refreshed.</b> An object this ObjectSpace holds for a changed row keeps its old values, and its next commit
    /// fails with the concurrency error when the class has a version (the statement moved it); reload it first. The statement runs at once, in its
    /// own transaction or behind a savepoint of the open block, and is never part of <c>CommitChanges</c>. It goes through the same row scope as
    /// every query and write (tenant, companies, soft delete, query filters of the update operation, global filters); a version class gets its
    /// version + 1 and the modified stamps. Hooks, a write gate or field access of the layer, and a class with owned children (for a delete)
    /// refuse the call (<c>SPO1177</c>). Experimental (D-64).
    /// </remarks>
    /// <exception cref="SpoObjectSpaceException">The operation is unsupported by this space, for example on a remote space (SPO1216) or a nested space (SPO1300).</exception>
    /// <exception cref="SpoCommitUncertainException">The standalone transaction's outcome is unknown (SPO1014). Verify the stored data before sending the write again.</exception>
    public static int ExecuteUpdate<T>(this IQueryable<T> source, Func<SpoSetBuilder<T>, SpoSetBuilder<T>> set) where T : class
    {
        var (space, builder) = BulkTarget(source, set);
        return space.ExecuteBulkAsync(false, EntityOf(source), source.Expression, builder, false, default).GetAwaiter().GetResult();
    }

    /// <summary>Asynchronously updates the selected rows in one set-based operation.</summary>
    /// <inheritdoc cref="ExecuteUpdate{T}(IQueryable{T}, Func{SpoSetBuilder{T}, SpoSetBuilder{T}})" path="/typeparam|/returns|/remarks|/exception"/>
    /// <param name="source">The ObjectSpace query that selects the rows to update.</param>
    /// <param name="set">Builds the column assignments for the selected rows.</param>
    /// <param name="cancellationToken">Cancels the update before its transaction commits.</param>
    public static Task<int> ExecuteUpdateAsync<T>(this IQueryable<T> source, Func<SpoSetBuilder<T>, SpoSetBuilder<T>> set, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (space, builder) = BulkTarget(source, set);
        return space.ExecuteBulkAsync(true, EntityOf(source), source.Expression, builder, false, cancellationToken);
    }

    /// <summary>
    /// Deletes every row the query selects with one statement, at once (D-137, card P1.F22.1): an <c>UPDATE</c> of the deleted columns for a soft-delete
    /// class, a <c>DELETE</c> (after the link rows of its many-to-many associations) otherwise. Returns the number of rows changed.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <returns>The number of rows deleted.</returns>
    /// <remarks>The same rules as <see cref="ExecuteUpdate{T}"/>; tracked objects are not refreshed.</remarks>
    /// <inheritdoc cref="ExecuteUpdate{T}(IQueryable{T}, Func{SpoSetBuilder{T}, SpoSetBuilder{T}})" path="/exception"/>
    public static int ExecuteDelete<T>(this IQueryable<T> source) where T : class
    {
        var (space, _) = BulkTarget<T>(source, null);
        return space.ExecuteBulkAsync<T>(false, EntityOf(source), source.Expression, null, false, default).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Deletes soft-deleted rows for good with one statement (D-137, card P1.F22.3): <c>Query&lt;T&gt;().OnlyDeleted().ExecuteDelete(purge: true)</c>.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c> that says <c>OnlyDeleted()</c>, on a class with soft delete.</param>
    /// <param name="purge">True purges soft-deleted rows. False uses the ordinary delete behavior.</param>
    /// <returns>The number of rows deleted.</returns>
    /// <remarks>The link rows of the rows go first. A row that is still referenced fails through the database's foreign key as the typed
    /// foreign-key violation, and the whole call is rolled back. A class with owned children refuses it (<c>SPO1177</c>).</remarks>
    /// <inheritdoc cref="ExecuteUpdate{T}(IQueryable{T}, Func{SpoSetBuilder{T}, SpoSetBuilder{T}})" path="/exception"/>
    public static int ExecuteDelete<T>(this IQueryable<T> source, bool purge) where T : class
    {
        var (space, _) = BulkTarget<T>(source, null);
        return space.ExecuteBulkAsync<T>(false, EntityOf(source), source.Expression, null, purge, default).GetAwaiter().GetResult();
    }

    /// <summary>The async twin of <see cref="ExecuteDelete{T}(IQueryable{T}, bool)"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="purge">True to delete soft-deleted rows for good.</param>
    /// <param name="cancellationToken">Cancels the call before the statement starts.</param>
    /// <returns>The number of rows deleted.</returns>
    /// <inheritdoc cref="ExecuteUpdate{T}(IQueryable{T}, Func{SpoSetBuilder{T}, SpoSetBuilder{T}})" path="/exception"/>
    public static Task<int> ExecuteDeleteAsync<T>(this IQueryable<T> source, bool purge, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (space, _) = BulkTarget<T>(source, null);
        return space.ExecuteBulkAsync<T>(true, EntityOf(source), source.Expression, null, purge, cancellationToken);
    }

    /// <summary>The async twin of <see cref="ExecuteDelete{T}(IQueryable{T})"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before the statement starts.</param>
    /// <returns>The number of rows deleted.</returns>
    /// <inheritdoc cref="ExecuteUpdate{T}(IQueryable{T}, Func{SpoSetBuilder{T}, SpoSetBuilder{T}})" path="/exception"/>
    public static Task<int> ExecuteDeleteAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (space, _) = BulkTarget<T>(source, null);
        return space.ExecuteBulkAsync<T>(true, EntityOf(source), source.Expression, null, false, cancellationToken);
    }

    /// <summary>
    /// Lets a bulk call run on a class whose hooks it cannot call (D-137, card P1.F22.2): <c>OnSaving</c>, <c>OnSavingServer</c> and
    /// <c>OnSaved</c> for an update, <c>OnDeleting</c> and <c>OnDeleted</c> for a delete. No hook is called and no ObjectSpace event is raised for the objects.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <returns>The query; it only has a meaning for <c>ExecuteUpdate</c> and <c>ExecuteDelete</c>.</returns>
    /// <remarks>It does not lift the other refusals: owned children, a write gate that cannot answer for a set, field access.</remarks>
    public static IQueryable<T> WithoutHooks<T>(this IQueryable<T> source) where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider.CreateQuery<T>(Expression.Call(null, ClassOf<T>.WithoutHooks, source.Expression));
    }

    private static Type EntityOf<T>(IQueryable<T> source) where T : class => ((ISpoQueryRoot)source.Provider).EntityType;

    private static (SpoObjectSpace Space, SpoSetBuilder<T>? Builder) BulkTarget<T>(IQueryable<T> source, Func<SpoSetBuilder<T>, SpoSetBuilder<T>>? set) where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Provider is not ISpoQueryRoot { Space: SpoObjectSpace space })
            throw new ArgumentException(Resources.CoreMessages.BulkNotAnObjectSpaceQuery, nameof(source));
        if (set is null)
            return (space, null);
        var builder = new SpoSetBuilder<T>();
        return (space, set(builder) ?? builder);
    }

    /// <summary>Includes soft-deleted rows in the results. Entities pending deletion in this ObjectSpace stay out.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <returns>The query including soft-deleted rows.</returns>
    public static IQueryable<T> IncludeDeleted<T>(this IQueryable<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider.CreateQuery<T>(Expression.Call(null, Of<T>.IncludeDeleted, source.Expression));
    }

    /// <summary>Filters the query with a <see cref="SpoFilter"/> (card P1.F18.5b): the same SQL as <c>Where</c> with the equivalent lambda.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="filter">
    /// The condition: built from a lambda, a text, a JSON tree or a stored filter, for <typeparamref name="T"/> or a class it derives from;
    /// context values are read from the ObjectSpace's context when the query runs.
    /// </param>
    /// <returns>The filtered query; several filters and lambdas are ANDed in the order written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="filter"/> is null.</exception>
    /// <exception cref="ArgumentException">The filter was built for a class <typeparamref name="T"/> does not derive from.</exception>
    /// <remarks>
    /// The filter goes through the one renderer every filter goes through (the query-filter seam, global filters, <c>FindObject</c>), so
    /// every value is a parameter and a field the provider cannot compare exactly is <c>SPO1013</c> when the query runs, as for a lambda.
    /// A supported filter shape can reuse the query's plan with the current operand values. As for a lambda <c>Where</c>, it must come before <c>Skip</c>,
    /// <c>Take</c>, <c>Select</c> and <c>GroupBy</c> (<c>SPO1013</c>). Experimental (D-64).
    /// </remarks>
    public static IQueryable<T> Where<T>(this IQueryable<T> source, SpoFilter filter) where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        SpoObjectSpace.CheckFilter<T>(filter);
        return source.Provider.CreateQuery<T>(Expression.Call(null, ClassOf<T>.Where, source.Expression, Expression.Constant(filter)));
    }

    /// <summary>Leaves one named global query filter out of this query (D-128, card P1.F10.7b).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="name">The name given in <c>[SpoGlobalFilter]</c> on the class.</param>
    /// <returns>The query without that filter; the SQL is the query's SQL without that one condition.</returns>
    /// <remarks>
    /// <para>
    /// The filter is left out of this query's own rows only, not of what it loads on the side (<c>Include</c>, lazy loads) and not of
    /// later calls. An unknown name is SPO1165 and a filter declared without <c>CanIgnore = true</c> is SPO1166, when the query runs.
    /// The tenant, the company and the query-filter seam (<c>ISpoQueryFilter</c>) can never be ignored, and soft delete has its own
    /// bypass, <see cref="IncludeDeleted{T}"/>. Several calls leave several filters out. Experimental (D-64, D-128).
    /// </para>
    /// </remarks>
    public static IQueryable<T> IgnoreFilter<T>(this IQueryable<T> source, string name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return source.Provider.CreateQuery<T>(Expression.Call(null, Of<T>.IgnoreFilter, source.Expression, Expression.Constant(name)));
    }

    /// <summary>Returns only the soft-deleted rows: what <c>Restore</c> and <c>Purge</c> work on.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <returns>The query over the deleted rows only.</returns>
    /// <remarks>
    /// The results are tracked like any query result, with <c>IsDeleted</c> true. On a class without soft delete the query fails
    /// with <c>SpoQueryNotSupportedException</c> (SPO1013), as <see cref="IncludeDeleted{T}"/> does. It wins over
    /// <see cref="IncludeDeleted{T}"/> when both are written. Experimental (D-64, D-80).
    /// </remarks>
    public static IQueryable<T> OnlyDeleted<T>(this IQueryable<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider.CreateQuery<T>(Expression.Call(null, Of<T>.OnlyDeleted, source.Expression));
    }

    /// <summary>Makes the query return read-only objects: not tracked, not in the identity map, and refusing every write.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <returns>The query; the SQL is the same, only what happens with the rows differs.</returns>
    /// <remarks>
    /// A read-only object belongs to no ObjectSpace: it may be kept after the ObjectSpace is disposed and read from several of them.
    /// Every setter on it throws <c>SpoObjectStateException</c> (SPO1089) before anything is stored, also from <c>OnLoaded</c>;
    /// <c>OnLoading</c> and <c>OnLoaded</c> run as for any loaded object. Two read-only queries return two instances of the same
    /// row; within one query a row has one instance. Objects that <c>Include</c> loads on a read-only query are read-only too.
    /// The query reads the database only: what this ObjectSpace has pending (a changed value, a pending delete) does not show.
    /// <c>Load</c>, <c>Delete</c> and the other calls that take a tracked object refuse a read-only one as "not tracked";
    /// <c>GetObject</c> returns the tracked object of the same row. It may be assigned to a reference property of a tracked object:
    /// only its key is saved. A projection (<c>Select</c>) was never tracked, so <c>ReadOnly()</c> changes nothing for it.
    /// Experimental (D-64, D-118).
    /// </remarks>
    public static IQueryable<T> ReadOnly<T>(this IQueryable<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider.CreateQuery<T>(Expression.Call(null, Of<T>.ReadOnly, source.Expression));
    }

    /// <summary>
    /// Sorts the query by a text sort (card P1.F18.5), for input from a user interface or an API: <c>"Total desc, Customer.Name"</c>
    /// becomes <c>OrderByDescending(x =&gt; x.Total).ThenBy(x =&gt; x.Customer.Name)</c>, the same expression and SQL as the LINQ form.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="sort">Keys separated by commas, each a member name or path with an optional <c>asc</c> or <c>desc</c> (case-insensitive).</param>
    /// <param name="options">The limits; null for <see cref="SpoFilterOptions.Default"/>.</param>
    /// <returns>The sorted query.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="sort"/> is null.</exception>
    /// <exception cref="Abstractions.Exceptions.SpoFilterSyntaxException">
    /// SPO1230: the text breaks the grammar or a limit, or names an unknown member, a member that is not stored, or a collection. The error
    /// gives the position and token kind, never the text.
    /// </exception>
    /// <remarks>
    /// Names are matched against the stored members, exact spelling; nothing of the text reaches SQL but validated names. What the LINQ
    /// form cannot sort by (for example a path the query translator does not take yet) fails with the same SPO1013 when the query runs.
    /// Experimental (D-64).
    /// </remarks>
    public static IOrderedQueryable<T> OrderBy<T>(this IQueryable<T> source, string sort, SpoFilterOptions? options = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sort);
        return SortParser.Apply(source, sort, options ?? SpoFilterOptions.Default, thenBy: false);
    }

    /// <summary>Adds the keys of a text sort after the query's current order (card P1.F18.5); see <see cref="OrderBy{T}(IQueryable{T}, string, SpoFilterOptions?)"/>.</summary>
    /// <typeparam name="T">The entity or view type.</typeparam>
    /// <param name="source">A sorted query.</param>
    /// <param name="sort">Keys separated by commas, each with an optional <c>asc</c> or <c>desc</c>.</param>
    /// <param name="options">The limits; null for <see cref="SpoFilterOptions.Default"/>.</param>
    /// <returns>The sorted query.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="sort"/> is null.</exception>
    /// <exception cref="Abstractions.Exceptions.SpoFilterSyntaxException">SPO1230, as for <see cref="OrderBy{T}(IQueryable{T}, string, SpoFilterOptions?)"/>.</exception>
    public static IOrderedQueryable<T> ThenBy<T>(this IOrderedQueryable<T> source, string sort, SpoFilterOptions? options = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sort);
        return SortParser.Apply(source, sort, options ?? SpoFilterOptions.Default, thenBy: true);
    }

    /// <summary>
    /// Reads one page of the query and, with <paramref name="count"/>, the number of rows it matches (card P1.F18.3): the rows of the page
    /// and one statement for the count.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">A sorted query from <c>ISpoObjectSpace.Query</c>: <c>OrderBy</c> before, no <c>Skip</c> or <c>Take</c>.</param>
    /// <param name="page">The page number, starting at 1.</param>
    /// <param name="size">The rows per page, from 1 to the model's maximum (<c>UseMaxPageSize</c>, 1000 by default).</param>
    /// <param name="count">False leaves the count out: <see cref="SpoPage{T}.TotalCount"/> is then null and <see cref="SpoPage{T}.HasNext"/> comes from the extra row read.</param>
    /// <returns>The page.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="page"/> is below 1, or <paramref name="size"/> is below 1 or above the maximum; nothing is corrected silently.</exception>
    /// <exception cref="SpoPagingException">SPO1280: the query has no <c>OrderBy</c>.</exception>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the query already uses <c>Skip</c> or <c>Take</c>, or is not an ObjectSpace query.</exception>
    /// <remarks>
    /// The primary key is always the last sort key, so the order is total. The page reads one row more than <paramref name="size"/> to
    /// know whether a row follows; page number and size are statement parameters. The count carries every filter of the rows (soft
    /// delete, tenant, company, query filters); only the sort and the limit are left out, and a grouped query is counted as a subquery.
    /// The rows go through the identity map like every query: a tracked object wins with its values and a row this ObjectSpace marked
    /// for delete is hidden, so a page can hold fewer than <paramref name="size"/> items while the count is the database's.
    /// The statements are not one snapshot. Experimental (D-64).
    /// </remarks>
    public static SpoPage<T> ToPage<T>(this IQueryable<T> source, int page, int size, bool count = true) where T : class =>
        Paging.RunAsync(false, source, page, size, count, default).GetAwaiter().GetResult();

    /// <summary>Asynchronously reads a page by its one-based page number.</summary>
    /// <inheritdoc cref="ToPage{T}(IQueryable{T}, int, int, bool)" path="/typeparam|/returns|/remarks|/exception"/>
    /// <param name="source">An ordered ObjectSpace query without <c>Skip</c> or <c>Take</c>.</param>
    /// <param name="page">The page number, starting at 1.</param>
    /// <param name="size">The rows per page, up to the model’s maximum.</param>
    /// <param name="count">Whether to query the total number of matching rows.</param>
    /// <param name="cancellationToken">Cancels the paging queries.</param>
    public static Task<SpoPage<T>> ToPageAsync<T>(this IQueryable<T> source, int page, int size, bool count = true, CancellationToken cancellationToken = default)
        where T : class =>
        Paging.RunAsync(true, source, page, size, count, cancellationToken);

    /// <summary>
    /// Reads the page of the query that follows a cursor (card P1.F18.4): keyset paging, so a page costs the same however far into the list it
    /// is, and rows added or removed between calls never move a row to another page. The first page takes a null cursor.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">A sorted query from <c>ISpoObjectSpace.Query</c>: <c>OrderBy</c> before, no <c>Skip</c>, <c>Take</c>, <c>Select</c>, <c>GroupBy</c> or <c>Join</c>.</param>
    /// <param name="cursor">The <see cref="SpoCursorPage{T}.NextCursor"/> of the previous page, or null for the first page. An empty text is not null: it is refused.</param>
    /// <param name="size">The rows per page, from 1 to the model's maximum (<c>UseMaxPageSize</c>, 1000 by default).</param>
    /// <param name="count">True also counts the rows the whole query matches (one more statement); the default leaves it out.</param>
    /// <returns>The page and the cursor of the next one.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is below 1 or above the maximum.</exception>
    /// <exception cref="SpoPagingException">SPO1280: the query has no <c>OrderBy</c>.</exception>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the query uses <c>Skip</c>, <c>Take</c>, <c>Select</c>, <c>GroupBy</c> or <c>Join</c>, or is not an ObjectSpace query.</exception>
    /// <exception cref="SpoCursorException">The cursor is refused before any statement: SPO1282 (changed, malformed or not ours), SPO1283 (signed with a key this application no longer has), SPO1284 (from another query: another filter, order, class, tenant or company); or SPO1285 (the next cursor would be longer than 1 024 characters, names the class only).</exception>
    /// <remarks>
    /// <para>
    /// The order is the query's order with the primary key as the last key, so it is total. A key that can be NULL sorts as everywhere:
    /// NULL first ascending, last descending. The condition "after the last row" compares with the same operand <c>ORDER BY</c> uses
    /// (the same collation), so a page never skips or repeats a row, also not for texts a database calls equal or for NULL keys, and it never
    /// reads rows of a page it skips. The row-value form <c>(a, b) &gt; (@1, @2)</c> is used where it means the same (SQLite and PostgreSQL, no
    /// nullable key, one direction); otherwise an expanded form with the NULL bucket spelled out.
    /// </para>
    /// <para>
    /// The cursor holds the key values of the last row the database returned for the page (not an in-memory value of a tracked instance),
    /// a fingerprint of the query and a signature (HMAC-SHA256), as URL-safe text of at most 1 024 characters. It is signed, <b>not
    /// encrypted</b>: the values of the sort keys can be read by anyone who has it, so a key must not be a secret. A cursor is refused
    /// for another query, class, tenant or company, but not for another page size or <paramref name="count"/>. Keys come from
    /// <c>SpoModelBuilder.UseCursorKeys</c>. <b>Without them one random key lives in the process: cursors stop working after a restart and between several app
    /// servers, and are then refused as SPO1283 (Expired), never silently, so production and multi-server hosts must configure keys.</b> Keys are secrets: keep them in
    /// configuration or a secret store, never in code. There
    /// are no backward cursors. The rest is as for <see cref="ToPage{T}(IQueryable{T}, int, int, bool)"/>. Experimental (D-64).
    /// </para>
    /// </remarks>
    public static SpoCursorPage<T> ToPageAfter<T>(this IQueryable<T> source, string? cursor, int size, bool count = false) where T : class =>
        CursorPaging.RunAsync(false, source, cursor, size, count, default).GetAwaiter().GetResult();

    /// <summary>
    /// Shows the SQL the query would run, with its parameters as names and types (card P1.F18.8, D-105 (3)). Nothing is opened or executed.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <returns>The statement text with parameter markers, and the name and type of each parameter.</returns>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the query is not one of an ObjectSpace on a provider that renders SQL, or it uses something the queries do not support (as when it runs).</exception>
    /// <remarks>
    /// <para>
    /// The text comes from the same translation, scope and renderer as execution: the tenant and company conditions, soft delete, global
    /// filters and the query filters of the context are in it, and the statement of the main read is the one a load sends. Includes and
    /// other statements that follow a read are not shown. <b>No value is in this result</b>: a filter value, a tenant or a user id
    /// is a parameter, shown by name and type.
    /// </para>
    /// <para>
    /// <b>For diagnostics only.</b> The text names the tables and columns of the model, so do not hand it to callers who must not learn the
    /// model. It is not an input for raw SQL execution. Like every error, an exception of this call never carries SQL or a value. Experimental (D-64).
    /// </para>
    /// </remarks>
    public static SpoSqlText ToSqlString<T>(this IQueryable<T> source) where T : class => source.ToSqlString(includeValues: false);

    /// <summary>
    /// <see cref="ToSqlString{T}(IQueryable{T})"/>, with the parameter values when asked for and the data layer switched them on
    /// (card P1.F23.4, D-190).
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="includeValues">True fills <see cref="SpoSqlTextParameter.Value"/>, redacted by the rule of <c>LogParameterValues</c>.</param>
    /// <returns>The statement text with parameter markers, and each parameter. The text never holds a value.</returns>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013, as for <see cref="ToSqlString{T}(IQueryable{T})"/>.</exception>
    /// <exception cref="SpoObjectSpaceException">SPO1494: <paramref name="includeValues"/> is true and the data layer did not switch on <c>LogParameterValues</c>.</exception>
    /// <remarks>Experimental (D-64).</remarks>
    public static SpoSqlText ToSqlString<T>(this IQueryable<T> source, bool includeValues) where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Provider is not ISpoQueryRoot { Space: SpoObjectSpace space } root)
            throw SpoQueryNotSupportedException.ForOperator("ToSqlString");
        return space.SqlTextOf(root.EntityType, source.Expression, includeValues);
    }

    /// <summary>The async twin of <see cref="ToPageAfter{T}(IQueryable{T}, string?, int, bool)"/>.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">A sorted query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cursor">The cursor of the previous page, or null for the first page.</param>
    /// <param name="size">The rows per page.</param>
    /// <param name="count">True also counts the rows the whole query matches.</param>
    /// <param name="cancellationToken">Cancels the call between its statements.</param>
    /// <returns>The page and the cursor of the next one.</returns>
    public static Task<SpoCursorPage<T>> ToPageAfterAsync<T>(this IQueryable<T> source, string? cursor, int size, bool count = false,
        CancellationToken cancellationToken = default) where T : class =>
        CursorPaging.RunAsync(true, source, cursor, size, count, cancellationToken);

    /// <summary>
    /// Reads one page with totals over every row the query matches (card P1.F18.3): the page's rows, then one statement of aggregates that
    /// also gives <see cref="SpoPage{T}.TotalCount"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TTotals">The type the totals expression builds.</typeparam>
    /// <param name="source">A sorted query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="page">The page number, starting at 1.</param>
    /// <param name="size">The rows per page, from 1 to the model's maximum.</param>
    /// <param name="totals">
    /// The totals, for example <c>t =&gt; new { Sum = t.Sum(i =&gt; i.Total), Count = t.Count() }</c>: <c>Count</c>, <c>LongCount</c>, <c>Sum</c>,
    /// <c>Min</c>, <c>Max</c> and <c>Average</c> of stored columns, in a new object, an object initializer or alone.
    /// </param>
    /// <returns>The page with <see cref="SpoPage{T, TTotals}.Totals"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">As for <see cref="ToPage{T}(IQueryable{T}, int, int, bool)"/>.</exception>
    /// <exception cref="SpoPagingException">SPO1280: the query has no <c>OrderBy</c>.</exception>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the totals use something outside the aggregates above, or the query is grouped or projected.</exception>
    /// <exception cref="InvalidOperationException">A <c>Min</c>, <c>Max</c> or <c>Average</c> of a column that is not nullable, when no row matches (as in LINQ).</exception>
    /// <remarks>The aggregates run in the database over the filtered query (a <c>decimal</c> is summed exactly, D-67). The rest is as for <see cref="ToPage{T}(IQueryable{T}, int, int, bool)"/>.</remarks>
    public static SpoPage<T, TTotals> ToPage<T, TTotals>(this IQueryable<T> source, int page, int size, Expression<Func<IQueryable<T>, TTotals>> totals)
        where T : class =>
        Paging.RunAsync(false, source, page, size, totals, default).GetAwaiter().GetResult();

    /// <summary>The async twin of <see cref="ToPage{T, TTotals}(IQueryable{T}, int, int, Expression{Func{IQueryable{T}, TTotals}})"/>.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TTotals">The type the totals expression builds.</typeparam>
    /// <param name="source">A sorted query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="page">The page number, starting at 1.</param>
    /// <param name="size">The rows per page.</param>
    /// <param name="totals">The totals.</param>
    /// <param name="cancellationToken">Cancels the call between its statements.</param>
    /// <returns>The page with totals.</returns>
    public static Task<SpoPage<T, TTotals>> ToPageAsync<T, TTotals>(this IQueryable<T> source, int page, int size,
        Expression<Func<IQueryable<T>, TTotals>> totals, CancellationToken cancellationToken = default) where T : class =>
        Paging.RunAsync(true, source, page, size, totals, cancellationToken);

    /// <summary>
    /// Reads a lookup list (card P1.F18.5c): the key and the entity's default property (<c>[DefaultProperty]</c>) of every row the query
    /// selects, as one two-column projection. Nothing is tracked.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TKey">The entity's key type (C# cannot infer it from <typeparamref name="T"/>, so it is written out).</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>; the usual filters apply (soft delete, tenant, company, query filters, global filters).</param>
    /// <returns>The items, sorted by the default property unless the query is already sorted.</returns>
    /// <exception cref="SpoLookupException">SPO1281: the class declares no default property, or it is not a text.</exception>
    /// <remarks>
    /// A default property that is not granted to the context is the field-access error. The list is the database's: pending changes of this
    /// ObjectSpace do not show. Use <see cref="SetReference{T, TTarget, TKey}"/> to assign an item's key to a reference without loading the
    /// target. Experimental (D-64).
    /// </remarks>
    public static List<SpoLookupItem<TKey>> ToLookupList<T, TKey>(this IQueryable<T> source)
        where T : class
        where TKey : notnull =>
        [.. Lookup.Build<T, TKey>(source)];

    /// <summary>The async twin of <see cref="ToLookupList{T, TKey}"/>.</summary>
    /// <typeparam name="T">The entity or view type.</typeparam>
    /// <typeparam name="TKey">The entity's or view's key type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before the statement starts.</param>
    /// <returns>The items.</returns>
    public static Task<List<SpoLookupItem<TKey>>> ToLookupListAsync<T, TKey>(this IQueryable<T> source, CancellationToken cancellationToken = default)
        where T : class
        where TKey : notnull =>
        Lookup.Build<T, TKey>(source).ToListAsync(cancellationToken);

    /// <summary>
    /// Points a reference of a tracked object at the row with the given key without loading the target (card P1.F18.5c), for example the
    /// <c>Id</c> of a <see cref="SpoLookupItem{TKey}"/>.
    /// </summary>
    /// <typeparam name="T">The object's class.</typeparam>
    /// <typeparam name="TTarget">The class the reference points to.</typeparam>
    /// <typeparam name="TKey">The target's key type.</typeparam>
    /// <param name="space">The ObjectSpace that tracks <paramref name="entity"/>.</param>
    /// <param name="entity">A tracked object.</param>
    /// <param name="reference">The reference property, for example <c>x =&gt; x.Customer</c>.</param>
    /// <param name="key">The target's key.</param>
    /// <exception cref="ArgumentException"><paramref name="space"/> is not an ObjectSpace of this library, or <paramref name="reference"/> is not a property access.</exception>
    /// <exception cref="SpoObjectSpaceException">The object is not tracked by this ObjectSpace (SPO1012).</exception>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the property is not a reference.</exception>
    /// <remarks>
    /// Tracked like the property setter: only the key column is saved, and nothing checks the key exists before the commit (the foreign
    /// key does). The reference reads as not loaded and loads on first use. Experimental (D-64).
    /// </remarks>
    public static void SetReference<T, TTarget, TKey>(this Abstractions.ObjectSpace.ISpoObjectSpace space, T entity, Expression<Func<T, TTarget?>> reference, TKey key)
        where T : SPOLiteObject
        where TTarget : SPOLiteObject<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(reference);
        if (space is not SpoObjectSpace own || reference.Body is not MemberExpression { Member.Name: var property } member || member.Expression != reference.Parameters[0])
            throw new ArgumentException(Resources.CoreMessages.LookupSetReferenceArguments, nameof(reference));
        own.SetReferenceByKey(entity, property, key);
    }

    /// <summary>
    /// Streams query results on demand. Queries with includes or other deferred fills stream through buffered chunks.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>; a query of another provider is returned as it is.</param>
    /// <returns>A sequence that runs the statement when it is first read.</returns>
    /// <exception cref="SpoQueryNotSupportedException">The query uses an unsupported streaming shape (SPO1013).</exception>
    /// <remarks>
    /// <para>
    /// A stream using one open reader keeps its ObjectSpace busy until the reader closes. Another call during that interval is
    /// refused (SPO1010), including a lazy load or commit from the loop body. A chunked stream closes the reader before yielding
    /// each chunk's rows. A stream started from a hook is refused. <c>Cancel()</c> stops the stream with
    /// <see cref="OperationCanceledException"/> before the next row.
    /// </para>
    /// <para>
    /// Results are tracked unless the query uses <c>ReadOnly()</c>. A row marked for delete in this ObjectSpace is left out.
    /// A chunked stream fixes the key list at the start and reads current values for each chunk. The default chunk size is 100.
    /// Experimental (D-64).
    /// </para>
    /// </remarks>
    public static IEnumerable<T> AsEnumerable<T>(this IQueryable<T> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Provider is not ISpoQueryRoot { Space: SpoObjectSpace space } root)
            return source;
        // A query with Include cannot hold a reader open while the related rows load: it runs in chunks (card P1.F18.6b). So does a query
        // whose objects have a backing-field reference to fill (D-180).
        return ChunkedStreaming.HasInclude(source.Expression) || space.StreamFills(typeof(T), source.Expression)
            ? ChunkedStreaming.Sync(source, ChunkedStreaming.DefaultChunkSize)
            : space.StreamQuery<T>(root.EntityType, source.Expression);
    }

    /// <summary>
    /// Streams the objects of the query in chunks of <paramref name="chunkSize"/> (card P1.F18.6b): the keys of the query are read first,
    /// then each chunk is loaded as a buffered read with the query's <c>Include</c>, so no reader is open while the loop runs.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">An entity query from <c>ISpoObjectSpace.Query</c>: <c>Where</c>, <c>OrderBy</c>, <c>Include</c>, <c>IncludeDeleted</c>, <c>OnlyDeleted</c>, <c>IgnoreFilter</c> and <c>ReadOnly</c> only.</param>
    /// <param name="chunkSize">The objects per chunk, 1 to 1000.</param>
    /// <returns>A sequence that reads the keys when it is first read.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="chunkSize"/> is outside 1 to 1000.</exception>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: the query pages, projects, groups or joins, or is not an entity query.</exception>
    /// <remarks>
    /// <para>
    /// Unlike <see cref="AsEnumerable{T}(IQueryable{T})"/>, the ObjectSpace is idle while a chunk is handed out and between chunks, so the
    /// loop may use it, a commit included. A query with <c>Include</c> is always streamed this way (with 100 objects per chunk).
    /// </para>
    /// <para>
    /// <b>Each chunk is consistent on its own, not the whole stream.</b> The keys and their order are fixed when the stream starts: a
    /// row that changes between chunks is seen in its new state (or not at all when it was deleted), and a row added later is not seen.
    /// The key list stays in memory for the whole stream. The order is the query's order with the key last, as for every query.
    /// Use a transaction block around a buffered query for a snapshot. Experimental (D-64).
    /// </para>
    /// </remarks>
    public static IEnumerable<T> AsEnumerable<T>(this IQueryable<T> source, int chunkSize) where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        return ChunkedStreaming.Sync(source, chunkSize);
    }

    /// <summary>The async twin of <see cref="AsEnumerable{T}(IQueryable{T}, int)"/> (card P1.F18.6b).</summary>
    /// <typeparam name="T">The entity or view type.</typeparam>
    /// <param name="source">An entity or view query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="chunkSize">The objects per chunk, 1 to 1000.</param>
    /// <param name="cancellationToken">Cancels between chunks.</param>
    /// <returns>A sequence that reads the keys when it is first read.</returns>
    public static IAsyncEnumerable<T> AsAsyncEnumerable<T>(this IQueryable<T> source, int chunkSize, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        return ChunkedStreaming.Async(source, chunkSize, cancellationToken);
    }

    /// <summary>The async twin of <see cref="AsEnumerable{T}(IQueryable{T})"/>: <c>await foreach</c> over the rows as they arrive (card P1.F18.6a).</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels between rows; the reader is closed.</param>
    /// <returns>A sequence that runs the statement when it is first read.</returns>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013: as for <see cref="AsEnumerable{T}(IQueryable{T})"/>, or the query is not an ObjectSpace query.</exception>
    /// <remarks>The same busy rules as <see cref="AsEnumerable{T}(IQueryable{T})"/>. Experimental (D-64).</remarks>
    public static IAsyncEnumerable<T> AsAsyncEnumerable<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Provider is not ISpoQueryRoot { Space: SpoObjectSpace space } root)
            throw SpoQueryNotSupportedException.ForOperator(nameof(AsAsyncEnumerable));
        return ChunkedStreaming.HasInclude(source.Expression) || space.StreamFills(typeof(T), source.Expression)
            ? ChunkedStreaming.Async(source, ChunkedStreaming.DefaultChunkSize, cancellationToken)
            : space.StreamQueryAsync<T>(root.EntityType, source.Expression, cancellationToken);
    }

    /// <summary>Runs the query and returns the results.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The results, tracked by the ObjectSpace.</returns>
    public static Task<List<T>> ToListAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        return source is ISpoQuerySource<T> query
            ? query.ToListAsync(cancellationToken)
            : throw SpoQueryNotSupportedException.ForOperator(nameof(ToListAsync));
    }

    /// <summary>Returns the first row; throws <see cref="InvalidOperationException"/> when there is none.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T> FirstAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) => Run<T, T>(source, nameof(Queryable.First), Terminals<T>.First, null, cancellationToken);

    /// <summary>Returns the first row; throws <see cref="InvalidOperationException"/> when there is none.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="predicate">A filter the rows must match, as in <c>Where</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T> FirstAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Run<T, T>(source, nameof(Queryable.First), Terminals<T>.FirstWhere, predicate, cancellationToken);

    /// <summary>Returns the first row, or null when there is none.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T?> FirstOrDefaultAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) => Run<T, T?>(source, nameof(Queryable.FirstOrDefault), Terminals<T>.FirstOrDefault, null, cancellationToken);

    /// <summary>Returns the first row, or null when there is none.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="predicate">A filter the rows must match, as in <c>Where</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T?> FirstOrDefaultAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Run<T, T?>(source, nameof(Queryable.FirstOrDefault), Terminals<T>.FirstOrDefaultWhere, predicate, cancellationToken);

    /// <summary>Returns the only row; throws <see cref="InvalidOperationException"/> when there is none or more than one.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T> SingleAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) => Run<T, T>(source, nameof(Queryable.Single), Terminals<T>.Single, null, cancellationToken);

    /// <summary>Returns the only row; throws <see cref="InvalidOperationException"/> when there is none or more than one.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="predicate">A filter the rows must match, as in <c>Where</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T> SingleAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Run<T, T>(source, nameof(Queryable.Single), Terminals<T>.SingleWhere, predicate, cancellationToken);

    /// <summary>Returns the only row, or null when there is none; throws <see cref="InvalidOperationException"/> when there is more than one.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T?> SingleOrDefaultAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) => Run<T, T?>(source, nameof(Queryable.SingleOrDefault), Terminals<T>.SingleOrDefault, null, cancellationToken);

    /// <summary>Returns the only row, or null when there is none; throws <see cref="InvalidOperationException"/> when there is more than one.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="predicate">A filter the rows must match, as in <c>Where</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<T?> SingleOrDefaultAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Run<T, T?>(source, nameof(Queryable.SingleOrDefault), Terminals<T>.SingleOrDefaultWhere, predicate, cancellationToken);

    /// <summary>Counts the rows in the database.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<int> CountAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) => Run<T, int>(source, nameof(Queryable.Count), Terminals<T>.Count, null, cancellationToken);

    /// <summary>Counts the rows in the database.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="predicate">A filter the rows must match, as in <c>Where</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<int> CountAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Run<T, int>(source, nameof(Queryable.Count), Terminals<T>.CountWhere, predicate, cancellationToken);

    /// <summary>Counts the rows in the database.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<long> LongCountAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) => Run<T, long>(source, nameof(Queryable.LongCount), Terminals<T>.LongCount, null, cancellationToken);

    /// <summary>Counts the rows in the database.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="predicate">A filter the rows must match, as in <c>Where</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<long> LongCountAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Run<T, long>(source, nameof(Queryable.LongCount), Terminals<T>.LongCountWhere, predicate, cancellationToken);

    /// <summary>Tells whether the database has a matching row.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<bool> AnyAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) => Run<T, bool>(source, nameof(Queryable.Any), Terminals<T>.Any, null, cancellationToken);

    /// <summary>Tells whether the database has a matching row.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="predicate">A filter the rows must match, as in <c>Where</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The result.</returns>
    public static Task<bool> AnyAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Run<T, bool>(source, nameof(Queryable.Any), Terminals<T>.AnyWhere, predicate, cancellationToken);

    /// <summary>Returns true if every row matches the predicate, including when there are no rows.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="predicate">The condition every row must satisfy.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<bool> AllAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Run<T, bool>(source, nameof(Queryable.All), Terminals<T>.All, predicate, cancellationToken);
    }

    /// <summary>Returns true if the query contains the value or entity key.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="value">The value or entity key to find.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<bool> ContainsAsync<T>(this IQueryable<T> source, T value, CancellationToken cancellationToken = default) =>
        RunArgument<T, bool>(source, Terminals<T>.Contains, Expression.Constant(value, typeof(T)), cancellationToken);

    /// <summary>Returns the last row of an explicitly ordered query.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<T> LastAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
        Run<T, T>(source, nameof(Queryable.Last), Terminals<T>.Last, null, cancellationToken);

    /// <summary>Returns the last matching row of an explicitly ordered query.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="predicate">The filter applied before selecting the last row.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<T> LastAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Run<T, T>(source, nameof(Queryable.Last), Terminals<T>.LastWhere, predicate, cancellationToken);
    }

    /// <summary>Returns the last row of an explicitly ordered query, or the default value.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<T?> LastOrDefaultAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
        Run<T, T?>(source, nameof(Queryable.LastOrDefault), Terminals<T>.LastOrDefault, null, cancellationToken);

    /// <summary>Returns the last matching row of an explicitly ordered query, or the default value.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="predicate">The filter applied before selecting the last row.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<T?> LastOrDefaultAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Run<T, T?>(source, nameof(Queryable.LastOrDefault), Terminals<T>.LastOrDefaultWhere, predicate, cancellationToken);
    }

    /// <summary>Returns the row at a zero-based offset in an explicitly ordered query.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="index">The zero-based position in the ordered result.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<T> ElementAtAsync<T>(this IQueryable<T> source, int index, CancellationToken cancellationToken = default) =>
        RunArgument<T, T>(source, Terminals<T>.ElementAt, Expression.Constant(index), cancellationToken);

    /// <summary>Returns the row at a zero-based offset in an explicitly ordered query, or the default value.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="index">The zero-based position in the ordered result.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<T?> ElementAtOrDefaultAsync<T>(this IQueryable<T> source, int index, CancellationToken cancellationToken = default) =>
        RunArgument<T, T?>(source, Terminals<T>.ElementAtOrDefault, Expression.Constant(index), cancellationToken);

    /// <summary>Asynchronously executes the query and returns its rows as an array.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static async Task<T[]> ToArrayAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
        (await source.ToListAsync(cancellationToken).ConfigureAwait(false)).ToArray();

    /// <summary>Asynchronously executes the query and indexes the results by the selected key.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <typeparam name="TKey">The dictionary key type.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="keySelector">Selects a dictionary key from each result.</param>
    /// <param name="comparer">Compares dictionary keys, or null for the default equality comparer.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static Task<Dictionary<TKey, T>> ToDictionaryAsync<T, TKey>(this IQueryable<T> source, Func<T, TKey> keySelector,
        IEqualityComparer<TKey>? comparer = null, CancellationToken cancellationToken = default) where TKey : notnull =>
        ToDictionaryAsync(source, keySelector, static value => value, comparer, cancellationToken);

    /// <summary>Asynchronously executes the query and builds a dictionary from the selected keys and values.</summary>
    /// <typeparam name="T">The type of the query result.</typeparam>
    /// <typeparam name="TKey">The dictionary key type.</typeparam>
    /// <typeparam name="TValue">The dictionary value type.</typeparam>
    /// <param name="source">The ObjectSpace query to execute.</param>
    /// <param name="keySelector">Selects a dictionary key from each result.</param>
    /// <param name="elementSelector">Selects the dictionary value for each result.</param>
    /// <param name="comparer">Compares dictionary keys, or null for the default equality comparer.</param>
    /// <param name="cancellationToken">Cancels execution of the query.</param>
    public static async Task<Dictionary<TKey, TValue>> ToDictionaryAsync<T, TKey, TValue>(this IQueryable<T> source, Func<T, TKey> keySelector,
        Func<T, TValue> elementSelector, IEqualityComparer<TKey>? comparer = null, CancellationToken cancellationToken = default) where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(keySelector);
        ArgumentNullException.ThrowIfNull(elementSelector);
        var rows = await source.ToListAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return rows.ToDictionary(keySelector, elementSelector, comparer);
    }

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<int> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, int>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, int, int>(source, nameof(Queryable.Sum), Sums<T>.Int32, selector, cancellationToken);

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<long> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, long>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, long, long>(source, nameof(Queryable.Sum), Sums<T>.Int64, selector, cancellationToken);

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<double> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, double>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, double, double>(source, nameof(Queryable.Sum), Sums<T>.Double, selector, cancellationToken);

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<int?> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, int?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, int?, int?>(source, nameof(Queryable.Sum), Sums<T>.Int32Nullable, selector, cancellationToken);

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<long?> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, long?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, long?, long?>(source, nameof(Queryable.Sum), Sums<T>.Int64Nullable, selector, cancellationToken);

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<double?> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, double?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, double?, double?>(source, nameof(Queryable.Sum), Sums<T>.DoubleNullable, selector, cancellationToken);

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c>; a <c>decimal</c> is summed exactly (D-67).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<decimal> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, decimal, decimal>(source, nameof(Queryable.Sum), Sums<T>.Decimal, selector, cancellationToken);

    /// <summary>Sums a column in the database, as <c>Queryable.Sum</c>; a <c>decimal</c> is summed exactly (D-67).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The sum; zero when there are no values.</returns>
    public static Task<decimal?> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, decimal?, decimal?>(source, nameof(Queryable.Sum), Sums<T>.DecimalNullable, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<double> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, int>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, int, double>(source, nameof(Queryable.Average), Averages<T>.Int32, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<double> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, long>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, long, double>(source, nameof(Queryable.Average), Averages<T>.Int64, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<double> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, double>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, double, double>(source, nameof(Queryable.Average), Averages<T>.Double, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<double?> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, int?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, int?, double?>(source, nameof(Queryable.Average), Averages<T>.Int32Nullable, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<double?> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, long?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, long?, double?>(source, nameof(Queryable.Average), Averages<T>.Int64Nullable, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<double?> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, double?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, double?, double?>(source, nameof(Queryable.Average), Averages<T>.DoubleNullable, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c>; a <c>decimal</c> is the exact sum divided by the count, never floating point (D-67).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<decimal> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, decimal, decimal>(source, nameof(Queryable.Average), Averages<T>.Decimal, selector, cancellationToken);

    /// <summary>Averages a column in the database, as <c>Queryable.Average</c>; a <c>decimal</c> is the exact sum divided by the count, never floating point (D-67).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The mean; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<decimal?> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal?>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, decimal?, decimal?>(source, nameof(Queryable.Average), Averages<T>.DecimalNullable, selector, cancellationToken);

    /// <summary>Finds the smallest value of a column in the database, as <c>Queryable.Min</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TResult">The selected column’s value type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The smallest value; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<TResult> MinAsync<T, TResult>(this IQueryable<T> source, Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, TResult, TResult>(source, nameof(Queryable.Min), MinMax<T, TResult>.Min, selector, cancellationToken);

    /// <summary>Finds the largest value of a column in the database, as <c>Queryable.Max</c> (S-05b1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TResult">The selected column’s value type.</typeparam>
    /// <param name="source">A query from <c>ISpoObjectSpace.Query</c>.</param>
    /// <param name="selector">The column, as <c>x => x.Column</c>.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <returns>The largest value; null for a nullable column with no values, otherwise an error for no values.</returns>
    public static Task<TResult> MaxAsync<T, TResult>(this IQueryable<T> source, Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default) =>
        RunSelector<T, TResult, TResult>(source, nameof(Queryable.Max), MinMax<T, TResult>.Max, selector, cancellationToken);

    private static Task<TResult> RunSelector<T, TValue, TResult>(IQueryable<T> source, string operatorName, MethodInfo method, Expression<Func<T, TValue>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selector);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is not ISpoQuerySource<T> query)
            throw SpoQueryNotSupportedException.ForOperator(operatorName);
        return query.ExecuteAsync<TResult>(Expression.Call(null, method, source.Expression, Expression.Quote(selector)), cancellationToken);
    }

    private static Task<TResult> Run<T, TResult>(IQueryable<T> source, string operatorName, MethodInfo method, Expression<Func<T, bool>>? predicate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is not ISpoQuerySource<T> query)
            throw SpoQueryNotSupportedException.ForOperator(operatorName);
        var call = predicate is null
            ? Expression.Call(null, method, source.Expression)
            : Expression.Call(null, method, source.Expression, Expression.Quote(predicate));
        return query.ExecuteAsync<TResult>(call, cancellationToken);
    }

    private static Task<TResult> RunArgument<T, TResult>(IQueryable<T> source, MethodInfo method, Expression argument, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (source is not ISpoQuerySource<T> query)
            throw SpoQueryNotSupportedException.ForOperator(method.Name);
        return query.ExecuteAsync<TResult>(Expression.Call(null, method, source.Expression, argument), cancellationToken);
    }

    // The closed generic methods the expressions call, taken once per type argument from a delegate (as Queryable does), never through
    // MakeGenericMethod: the compiler instantiates them, so trimming and native AOT keep them, and no lookup runs per call.
    private static class Of<T>
    {
        internal static readonly MethodInfo IncludeDeleted = new Func<IQueryable<T>, IQueryable<T>>(SpoQueryableExtensions.IncludeDeleted).Method;
        internal static readonly MethodInfo IgnoreFilter = new Func<IQueryable<T>, string, IQueryable<T>>(SpoQueryableExtensions.IgnoreFilter).Method;
        internal static readonly MethodInfo OnlyDeleted = new Func<IQueryable<T>, IQueryable<T>>(SpoQueryableExtensions.OnlyDeleted).Method;
        internal static readonly MethodInfo ReadOnly = new Func<IQueryable<T>, IQueryable<T>>(SpoQueryableExtensions.ReadOnly).Method;
    }

    private static class ClassOf<T> where T : class
    {
        internal static readonly MethodInfo WithoutHooks = new Func<IQueryable<T>, IQueryable<T>>(SpoQueryableExtensions.WithoutHooks).Method;
        internal static readonly MethodInfo Where = new Func<IQueryable<T>, SpoFilter, IQueryable<T>>(SpoQueryableExtensions.Where).Method;
    }

    private static class IncludeOf<T, TProperty> where T : SPOLiteObject
    {
        internal static readonly MethodInfo Method =
            new Func<IQueryable<T>, Expression<Func<T, TProperty>>, ISpoIncludableQueryable<T, TProperty>>(Include).Method;
    }

    private static class ThenIncludeOf<T, TPrevious, TNext> where T : SPOLiteObject
    {
        internal static readonly MethodInfo Reference =
            new Func<ISpoIncludableQueryable<T, TPrevious>, Expression<Func<TPrevious, TNext>>, ISpoIncludableQueryable<T, TNext>>(ThenInclude).Method;
        internal static readonly MethodInfo Collection =
            new Func<ISpoIncludableQueryable<T, IReadOnlyList<TPrevious>>, Expression<Func<TPrevious, TNext>>, ISpoIncludableQueryable<T, TNext>>(ThenInclude).Method;
    }

    private static class Terminals<T>
    {
        internal static readonly MethodInfo All = new Func<IQueryable<T>, Expression<Func<T, bool>>, bool>(Queryable.All).Method;
        internal static readonly MethodInfo Contains = new Func<IQueryable<T>, T, bool>(Queryable.Contains).Method;
        internal static readonly MethodInfo Last = new Func<IQueryable<T>, T>(Queryable.Last).Method;
        internal static readonly MethodInfo LastWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, T>(Queryable.Last).Method;
        internal static readonly MethodInfo LastOrDefault = new Func<IQueryable<T>, T?>(Queryable.LastOrDefault).Method;
        internal static readonly MethodInfo LastOrDefaultWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, T?>(Queryable.LastOrDefault).Method;
        internal static readonly MethodInfo ElementAt = new Func<IQueryable<T>, int, T>(Queryable.ElementAt).Method;
        internal static readonly MethodInfo ElementAtOrDefault = new Func<IQueryable<T>, int, T?>(Queryable.ElementAtOrDefault).Method;
        internal static readonly MethodInfo First = new Func<IQueryable<T>, T>(Queryable.First).Method;
        internal static readonly MethodInfo FirstWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, T>(Queryable.First).Method;
        internal static readonly MethodInfo FirstOrDefault = new Func<IQueryable<T>, T?>(Queryable.FirstOrDefault).Method;
        internal static readonly MethodInfo FirstOrDefaultWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, T?>(Queryable.FirstOrDefault).Method;
        internal static readonly MethodInfo Single = new Func<IQueryable<T>, T>(Queryable.Single).Method;
        internal static readonly MethodInfo SingleWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, T>(Queryable.Single).Method;
        internal static readonly MethodInfo SingleOrDefault = new Func<IQueryable<T>, T?>(Queryable.SingleOrDefault).Method;
        internal static readonly MethodInfo SingleOrDefaultWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, T?>(Queryable.SingleOrDefault).Method;
        internal static readonly MethodInfo Count = new Func<IQueryable<T>, int>(Queryable.Count).Method;
        internal static readonly MethodInfo CountWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, int>(Queryable.Count).Method;
        internal static readonly MethodInfo LongCount = new Func<IQueryable<T>, long>(Queryable.LongCount).Method;
        internal static readonly MethodInfo LongCountWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, long>(Queryable.LongCount).Method;
        internal static readonly MethodInfo Any = new Func<IQueryable<T>, bool>(Queryable.Any).Method;
        internal static readonly MethodInfo AnyWhere = new Func<IQueryable<T>, Expression<Func<T, bool>>, bool>(Queryable.Any).Method;
    }

    private static class Sums<T>
    {
        internal static readonly MethodInfo Int32 = new Func<IQueryable<T>, Expression<Func<T, int>>, int>(Queryable.Sum).Method;
        internal static readonly MethodInfo Int64 = new Func<IQueryable<T>, Expression<Func<T, long>>, long>(Queryable.Sum).Method;
        internal static readonly MethodInfo Double = new Func<IQueryable<T>, Expression<Func<T, double>>, double>(Queryable.Sum).Method;
        internal static readonly MethodInfo Decimal = new Func<IQueryable<T>, Expression<Func<T, decimal>>, decimal>(Queryable.Sum).Method;
        internal static readonly MethodInfo Int32Nullable = new Func<IQueryable<T>, Expression<Func<T, int?>>, int?>(Queryable.Sum).Method;
        internal static readonly MethodInfo Int64Nullable = new Func<IQueryable<T>, Expression<Func<T, long?>>, long?>(Queryable.Sum).Method;
        internal static readonly MethodInfo DoubleNullable = new Func<IQueryable<T>, Expression<Func<T, double?>>, double?>(Queryable.Sum).Method;
        internal static readonly MethodInfo DecimalNullable = new Func<IQueryable<T>, Expression<Func<T, decimal?>>, decimal?>(Queryable.Sum).Method;
    }

    private static class Averages<T>
    {
        internal static readonly MethodInfo Int32 = new Func<IQueryable<T>, Expression<Func<T, int>>, double>(Queryable.Average).Method;
        internal static readonly MethodInfo Int64 = new Func<IQueryable<T>, Expression<Func<T, long>>, double>(Queryable.Average).Method;
        internal static readonly MethodInfo Double = new Func<IQueryable<T>, Expression<Func<T, double>>, double>(Queryable.Average).Method;
        internal static readonly MethodInfo Decimal = new Func<IQueryable<T>, Expression<Func<T, decimal>>, decimal>(Queryable.Average).Method;
        internal static readonly MethodInfo Int32Nullable = new Func<IQueryable<T>, Expression<Func<T, int?>>, double?>(Queryable.Average).Method;
        internal static readonly MethodInfo Int64Nullable = new Func<IQueryable<T>, Expression<Func<T, long?>>, double?>(Queryable.Average).Method;
        internal static readonly MethodInfo DoubleNullable = new Func<IQueryable<T>, Expression<Func<T, double?>>, double?>(Queryable.Average).Method;
        internal static readonly MethodInfo DecimalNullable = new Func<IQueryable<T>, Expression<Func<T, decimal?>>, decimal?>(Queryable.Average).Method;
    }

    private static class MinMax<T, TResult>
    {
        internal static readonly MethodInfo Min = new Func<IQueryable<T>, Expression<Func<T, TResult>>, TResult?>(Queryable.Min).Method;
        internal static readonly MethodInfo Max = new Func<IQueryable<T>, Expression<Func<T, TResult>>, TResult?>(Queryable.Max).Method;
    }
}
