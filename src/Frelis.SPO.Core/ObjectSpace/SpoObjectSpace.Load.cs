using Frelis.SPO.Abstractions.Entities;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Load, LoadAsync and Query(parent, collection): explicit loading after the query (D-58, D-63). Sync twins run the async core (D-47).
internal sealed partial class SpoObjectSpace
{
    public void Load<T, TProperty>(T entity, Expression<Func<T, TProperty>> navigation) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entity);
        LoadCoreAsync(false, [entity], navigation, default).GetAwaiter().GetResult();
    }

    public void Load<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> navigation) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entities);
        LoadCoreAsync(false, entities, navigation, default).GetAwaiter().GetResult();
    }

    public Task LoadAsync<T, TProperty>(T entity, Expression<Func<T, TProperty>> navigation, CancellationToken cancellationToken = default) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entity);
        cancellationToken.ThrowIfCancellationRequested();
        return LoadCoreAsync(true, [entity], navigation, cancellationToken);
    }

    public Task LoadAsync<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> navigation, CancellationToken cancellationToken = default) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(entities);
        cancellationToken.ThrowIfCancellationRequested();
        return LoadCoreAsync(true, entities, navigation, cancellationToken);
    }

    private Task LoadCoreAsync<T>(bool async, IEnumerable<T> entities, LambdaExpression navigation, CancellationToken ct) where T : SPOLiteObject
    {
        if (!CanRetryRead)
            return LoadCoreOnceAsync(async, entities, navigation, ct);
        var list = entities as IReadOnlyCollection<T> ?? [.. entities]; // a one-shot sequence must survive a second attempt
        return RetryReadAsync<bool>(async, "load", ct, async () =>
        {
            await LoadCoreOnceAsync(async, list, navigation, ct);
            return true;
        });
    }

    private async Task LoadCoreOnceAsync<T>(bool async, IEnumerable<T> entities, LambdaExpression navigation, CancellationToken ct) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var nested = Enter(CallKind.Read, "Load");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "LoadAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            var info = InfoFor(typeof(T));
            var association = Navigation(info, navigation);
            // All parents are checked before anything is read, so a bad entity in the list loads nothing.
            var parents = new List<object>();
            foreach (var entity in entities)
            {
                ArgumentNullException.ThrowIfNull(entity, nameof(entities));
                if (!TryRecord(info, entity, out _))
                    throw new SpoObjectSpaceException(
                        SpoObjectSpaceException.LoadNotTracked, CoreMessages.ObjectSpaceLoadNotTracked(info.Metadata.ClrName));
                if (!parents.Any(p => ReferenceEquals(p, entity)))
                    parents.Add(entity);
            }
            // Loading again replaces what was loaded; a query's IncludeDeleted() has no counterpart here, so deleted children stay hidden.
            var target = InfoFor(association.TargetClrType);
            var loaded = await LoadAssociationAsync(async, info, association, target, parents, false, ct, auditRead: true);
            // D-180: what Load read is filled like any loaded object (not in strict mode: Load fills only what it names).
            if (loaded.Count > 0 && Fills(target))
                await FillAtLoadAsync(async, loaded, ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked; // D-86: the provider's lock error as the typed one, with the provider's exception inside
        }
        finally
        {
            Leave(nested);
        }
    }

    public IQueryable<TChild> Query<TParent, TChild>(TParent parent, Expression<Func<TParent, SpoCollection<TChild>>> collection)
        where TParent : SPOLiteObject where TChild : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(parent);
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        var info = InfoFor(typeof(TParent));
        var association = Navigation(info, collection);
        if (association.Kind != AssociationKind.Collection || association.ForeignKeyFieldNumbers.Count == 0)
            throw SpoQueryNotSupportedException.ForOperator(association.Name);
        var target = KeyedLoad.RowType(InfoFor(typeof(TChild)));
        // A parent without an Id is the parent of nothing tracked: the "not tracked" error of Load, not an argument error.
        if (!info.TryKeyOf(parent, out var parentKey))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.LoadNotTracked, CoreMessages.ObjectSpaceLoadNotTracked(info.Metadata.ClrName));

        // The children whose reference column holds the parent's key: the same condition a collection load sends for one owner, as the
        // root restriction of an ordinary query. Where, OrderBy, Select and paging compose on it and run in SQL; the soft-delete filter
        // is the query's own. Nothing is evaluated on the client and nothing is loaded into the collection.
        var number = association.ForeignKeyFieldNumbers[0];
        var reference = target.Metadata.Properties.First(p => p.Number == number);
        if (remote is not null)
        {
            // A column predicate cannot travel: the same condition is sent as a filter on the child's reference (x => x.Parent.Id == key).
            var child = Expression.Parameter(typeof(TChild), "x");
            var parentReference = Expression.Property(child, EntityMembers.Find(typeof(TChild), reference.ClrName)!); // Safe: a stored property of TChild.
            var owner = Expression.Property(parentReference, EntityMembers.Find(parentReference.Type, nameof(SPOLiteObject<Guid>.Id))!); // Safe: every entity has an Id (D-110).
            var equal = Expression.Equal(owner, Expression.Constant(parentKey.ValueAt(0), owner.Type));
            return new SpoQueryable<TChild>(this, typeof(TChild)).Where(Expression.Lambda<Func<TChild, bool>>(equal, child));
        }
        var column = target.Table.Columns[target.FindColumn(reference.ClrName)].Name;
        SpoPredicate restriction = new SpoComparisonPredicate(column, SpoComparisonOperator.Equal, parentKey.ValueAt(0));
        if (KeyedLoad.RowPredicate(target) is { } rows)
            restriction = new SpoAndPredicate(restriction, rows);
        return new SpoQueryable<TChild>(this, typeof(TChild), restriction);
    }

    // The navigation named by x => x.Nav, taken from the generated metadata; anything else is outside the subset (SPO1013).
    private static AssociationMetadata Navigation(EntityInfo info, LambdaExpression navigation) =>
        navigation.Body is MemberExpression { Member: System.Reflection.PropertyInfo property, Expression: var owner } && owner == navigation.Parameters[0]
            ? info.Metadata.Associations.FirstOrDefault(a => a.Name == property.Name) ?? throw SpoQueryNotSupportedException.ForOperator(property.Name)
            : throw SpoQueryNotSupportedException.ForOperator("Load");
}
