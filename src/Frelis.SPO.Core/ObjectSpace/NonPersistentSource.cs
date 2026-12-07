using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// A registered source behind its class, without the type arguments (card P1.F5b.11): made by the generic registration, so no reflection.
internal abstract class NonPersistentSource
{
    public abstract ValueTask<IReadOnlyList<SPOLiteObject>> LoadAsync(
        bool async, EntityInfo info, SpoModel model, ISpoExecutionContext context, SpoFilter? filter, IReadOnlyList<SpoSourceSort> sort, int? skip, int? take, CancellationToken ct);

    public abstract ValueTask<long> CountAsync(bool async, EntityInfo info, SpoModel model, ISpoExecutionContext context, SpoFilter? filter, CancellationToken ct);

    public abstract ValueTask<SPOLiteObject?> FindAsync(bool async, EntityInfo info, ISpoExecutionContext context, SpoKeyValue key, CancellationToken ct);
}

internal sealed class NonPersistentSource<T, TKey>(ISpoNonPersistentSource<T, TKey> source) : NonPersistentSource
    where T : SPOLiteObject, ISpoObject<TKey>
    where TKey : notnull
{
    private sealed class Services(EntityInfo info, SpoModel model) : SpoSourceServices<T>
    {
        public override T CreateItem() => (T)info.Metadata.CreateInstance!(); // Safe: a model class has the generated factory, and it is T's.

        public override Func<T, bool> Predicate(SpoFilter filter, ISpoExecutionContext context) => filter.ToPredicate<T>(model, context);

        public override Exception Unsupported(string what) => SpoQueryNotSupportedException.ForOperator(what);
    }

    private static SpoSourceRequest<T> Request(
        EntityInfo info, SpoModel model, ISpoExecutionContext context, SpoFilter? filter = null, IReadOnlyList<SpoSourceSort>? sort = null, int? skip = null, int? take = null) =>
        new(new Services(info, model), context, filter, sort ?? [], skip, take);

    public override async ValueTask<IReadOnlyList<SPOLiteObject>> LoadAsync(
        bool async, EntityInfo info, SpoModel model, ISpoExecutionContext context, SpoFilter? filter, IReadOnlyList<SpoSourceSort> sort, int? skip, int? take, CancellationToken ct)
    {
        var request = Request(info, model, context, filter, sort, skip, take);
        IReadOnlyList<T> items;
        try
        {
            items = async ? await source.LoadAsync(request, ct) : source.Load(request);
        }
        catch (SpoSourceSyncMissingException)
        {
            throw AsyncOnly(info);
        }
        return items ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.SourceResultUnusable, CoreMessages.ObjectSpaceSourceResultUnusable(info.Metadata.ClrName));
    }

    public override async ValueTask<long> CountAsync(bool async, EntityInfo info, SpoModel model, ISpoExecutionContext context, SpoFilter? filter, CancellationToken ct)
    {
        var request = Request(info, model, context, filter);
        try
        {
            return async ? await source.CountAsync(request, ct) : source.Count(request);
        }
        catch (SpoSourceSyncMissingException)
        {
            throw AsyncOnly(info);
        }
    }

    public override async ValueTask<SPOLiteObject?> FindAsync(bool async, EntityInfo info, ISpoExecutionContext context, SpoKeyValue key, CancellationToken ct)
    {
        var typed = (TKey)key.ValueAt(0); // Safe: the key fits the entity, whose Id is a TKey.
        try
        {
            return async ? await source.FindAsync(typed, context, ct) : source.Find(typed, context);
        }
        catch (SpoSourceSyncMissingException)
        {
            throw AsyncOnly(info);
        }
    }

    private static SpoObjectSpaceException AsyncOnly(EntityInfo info) =>
        new(SpoObjectSpaceException.SourceAsyncOnly, CoreMessages.ObjectSpaceSourceAsyncOnly(info.Metadata.ClrName));
}
