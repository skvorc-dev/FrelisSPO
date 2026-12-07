using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Supplies the objects of one <c>[SpoNonPersistent]</c> class to queries (card P1.F5b.11, D-184): a report, the answer of a remote service, a
/// computed list. Registered once per class with <c>SpoModelBuilder.AddNonPersistentSource</c>.
/// </summary>
/// <typeparam name="T">The non-persistent class.</typeparam>
/// <typeparam name="TKey">Its key type.</typeparam>
/// <remarks>
/// <para>
/// The source applies the request's filter, sort and page itself, or refuses with <see cref="SpoSourceRequest{T}.Unsupported"/>; nothing is
/// evaluated, sorted or trimmed by the library, and more objects than <c>Take</c>, a key twice in one answer or an object of another class is <c>SPO1323</c>. Every
/// object it returns has an <c>Id</c> and belongs to no ObjectSpace, or to the calling one. It is attached to the calling ObjectSpace as a
/// loaded object; when the ObjectSpace (or, in a nested one, an ancestor) already holds an object with that <c>Id</c>, that one is the result
/// and the returned one is dropped. Nothing the source returns is ever stored.
/// </para>
/// <para>
/// One instance serves every ObjectSpace of the model, from several threads at once; keep no per-call state in it. It must not call back
/// into the ObjectSpace that asked. The sync members are for sync queries; a source that cannot answer without waiting leaves them out, and
/// a sync call over it is <c>SPO1324</c>. Experimental (D-64).
/// </para>
/// </remarks>
public interface ISpoNonPersistentSource<T, TKey>
    where T : SPOLiteObject, ISpoObject<TKey>
    where TKey : notnull
{
    /// <summary>The objects of a request: filtered, sorted and paged by the source.</summary>
    /// <param name="request">What is asked for.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The objects in order.</returns>
    ValueTask<IReadOnlyList<T>> LoadAsync(SpoSourceRequest<T> request, CancellationToken cancellationToken);

    /// <summary>How many objects match the request's filter. The request has no sort, skip or take.</summary>
    /// <param name="request">What is asked for.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The count.</returns>
    ValueTask<long> CountAsync(SpoSourceRequest<T> request, CancellationToken cancellationToken);

    /// <summary>The object with a key, or null when there is none.</summary>
    /// <param name="key">The key.</param>
    /// <param name="context">The execution context of the calling ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The object, or null.</returns>
    ValueTask<T?> FindAsync(TKey key, ISpoExecutionContext context, CancellationToken cancellationToken);

    /// <summary>The sync form of <see cref="LoadAsync"/>.</summary>
    /// <param name="request">What is asked for.</param>
    /// <returns>The objects in order.</returns>
    IReadOnlyList<T> Load(SpoSourceRequest<T> request) => throw new SpoSourceSyncMissingException();

    /// <summary>The sync form of <see cref="CountAsync"/>.</summary>
    /// <param name="request">What is asked for.</param>
    /// <returns>The count.</returns>
    long Count(SpoSourceRequest<T> request) => throw new SpoSourceSyncMissingException();

    /// <summary>The sync form of <see cref="FindAsync"/>.</summary>
    /// <param name="key">The key.</param>
    /// <param name="context">The execution context of the calling ObjectSpace.</param>
    /// <returns>The object, or null.</returns>
    T? Find(TKey key, ISpoExecutionContext context) => throw new SpoSourceSyncMissingException();
}
