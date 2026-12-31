using System.Diagnostics.CodeAnalysis;
using Frelis.SPO.Core.Query;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private static readonly ConditionalWeakTable<Type, RuntimeAccess> RuntimeAccessors = new();

    public bool IsDisposed => disposed;

    [RequiresDynamicCode("A query for a runtime entity type constructs a closed generic query type.")]
    public IQueryable Query(Type entityType) => Access(entityType, queryable: true).Query(this);

    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    public object? GetObjectByKey(Type entityType, SpoKeyValue key) => Access(entityType).Get(this, key);

    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    public Task<object?> GetObjectByKeyAsync(Type entityType, SpoKeyValue key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Access(entityType).GetAsync(this, key, cancellationToken);
    }

    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    public object? FindObject(Type entityType, SpoFilter filter) => Access(entityType, queryable: true).Find(this, filter);

    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    public Task<object?> FindObjectAsync(Type entityType, SpoFilter filter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Access(entityType, queryable: true).FindAsync(this, filter, cancellationToken);
    }

    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    private RuntimeAccess Access(Type entityType, bool queryable = false)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        _ = queryable ? QueryableInfo(entityType) : InfoFor(entityType);
        return RuntimeAccessors.GetValue(entityType, CreateRuntimeAccess);
    }

    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "RuntimeAccess<T> has no dynamically accessed members requirements.")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "DynamicDependency preserves the parameterless constructor of RuntimeAccess<T>.")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(RuntimeAccess<>))]
    private static RuntimeAccess CreateRuntimeAccess(Type type) =>
        (RuntimeAccess)(Activator.CreateInstance(typeof(RuntimeAccess<>).MakeGenericType(type))
            ?? throw new InvalidOperationException(nameof(RuntimeAccess)));

    private abstract class RuntimeAccess
    {
        public abstract IQueryable Query(SpoObjectSpace space);
        public abstract IQueryable FilteredQuery(SpoObjectSpace space, SpoFilter filter);
        public abstract object? Get(SpoObjectSpace space, SpoKeyValue key);
        public abstract Task<object?> GetAsync(SpoObjectSpace space, SpoKeyValue key, CancellationToken ct);
        public abstract object? Find(SpoObjectSpace space, SpoFilter filter);
        public abstract Task<object?> FindAsync(SpoObjectSpace space, SpoFilter filter, CancellationToken ct);
    }

    private sealed class RuntimeAccess<T> : RuntimeAccess where T : class
    {
        public RuntimeAccess() { }

        public override IQueryable Query(SpoObjectSpace space) => space.Query<T>();
        public override IQueryable FilteredQuery(SpoObjectSpace space, SpoFilter filter) => space.Query<T>().Where(filter);
        public override object? Get(SpoObjectSpace space, SpoKeyValue key) => space.GetObjectByKey<T>(key);
        public override async Task<object?> GetAsync(SpoObjectSpace space, SpoKeyValue key, CancellationToken ct) =>
            await space.GetObjectByKeyAsync<T>(key, ct).ConfigureAwait(false);
        public override object? Find(SpoObjectSpace space, SpoFilter filter) => space.FindObject<T>(filter);
        public override async Task<object?> FindAsync(SpoObjectSpace space, SpoFilter filter, CancellationToken ct) =>
            await space.FindObjectAsync<T>(filter, ct).ConfigureAwait(false);
    }
}
