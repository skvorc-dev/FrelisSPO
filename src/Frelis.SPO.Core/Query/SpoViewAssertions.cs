using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>Checks for the developer's promises about views, meant for tests (card P1.F19.2).</summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SpoViewAssertions
{
    /// <summary>
    /// Checks that no two rows of the view <typeparamref name="TView"/> have the same <c>Id</c>; fails with <see cref="InvalidOperationException"/> when
    /// some do. A view has no primary key: uniqueness of its <c>Id</c> is the developer's promise, and cursor paging by <c>Id</c> would skip or repeat rows
    /// without it. An existing view also fails the check if any Id is null. One statement counts the <c>Id</c> values that more than one row has; no value is read.
    /// </summary>
    /// <typeparam name="TView">The view class.</typeparam>
    /// <param name="space">An ObjectSpace of the model that holds the view.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>A task that completes when every <c>Id</c> is known to be unique.</returns>
    /// <exception cref="InvalidOperationException">At least one <c>Id</c> belongs to more than one row (the message names the view and how many <c>Id</c> values); or the
    /// ObjectSpace is not one of a database model, or the model does not hold the view.</exception>
    public static async Task AssertUniqueIdsAsync<TView>(this ISpoObjectSpace space, CancellationToken cancellationToken = default)
        where TView : class
    {
        ArgumentNullException.ThrowIfNull(space);
        var name = typeof(TView).FullName!.Replace('+', '.');
        if (space is not SpoObjectSpace local || local.Model.Dialect is not { } dialect)
            throw new InvalidOperationException(CoreMessages.ViewNotInModel(name));
        var view = local.Model.Schema.ViewsToCheck.FirstOrDefault(v => string.Equals(v.ClrName, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(CoreMessages.ViewNotInModel(name));
        // The text is made of names the model validated and the dialect quotes; there is no value in it.
        var id = dialect.QuoteIdentifier(view.Table.PrimaryKey[^1]);
        var nullIds = view.IsExisting ? id + " IS NULL OR " : string.Empty;
        var sql = $"SELECT {dialect.CountExpression("*")} FROM (SELECT {id} FROM {dialect.QuoteTable(view.Name)} GROUP BY {id} HAVING {nullIds}{dialect.CountExpression("*")} > 1) AS {dialect.QuoteIdentifier("d")}";
        var found = await local.SqlQuery<long>(sql, new SpoSqlParameters(), new SpoSqlOptions { AcceptNotEnforcedReadOnly = true }).FirstOrDefaultAsync(cancellationToken);
        if (found > 0)
            throw new InvalidOperationException(CoreMessages.ViewIdsNotUnique(name, found));
    }
}
