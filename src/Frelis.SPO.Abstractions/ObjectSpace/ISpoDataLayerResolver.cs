namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Chooses the database of a data layer that is resolved at run time, for example a database per tenant (D-129, card P1.F10.13;
/// experimental, D-64).
/// </summary>
/// <remarks>
/// <para>
/// Registered with <c>SpoDataLayersBuilder.AddResolved</c> or <c>DefaultResolved</c>. The factory asks it once per ObjectSpace it
/// creates on the layer, with the ObjectSpace's execution context, and once per <c>Migrate</c>, <c>Activate</c> or
/// <c>GetMigrationStatus</c> call that names a target key, with that key in <see cref="SpoDataLayerRequest.TargetKey"/>.
/// </para>
/// <para>
/// It runs on the hot path of every ObjectSpace: it must be fast, thread-safe and free of database calls of its own, so an application
/// caches its catalog of tenants. It must return the same key and the same database for the same tenant. FrankenSPO never builds a
/// connection string from a value itself and never names the target's connection in a message, log line or trace: only the key.
/// </para>
/// </remarks>
public interface ISpoDataLayerResolver
{
    /// <summary>The target for <paramref name="request"/>: a key and how to reach its database.</summary>
    /// <param name="request">The layer, the execution context and, for a call by key, the key asked for.</param>
    /// <returns>The target. When <see cref="SpoDataLayerRequest.TargetKey"/> is set, a target with exactly that key.</returns>
    /// <remarks>A null answer, or a target for another key than the one asked for, is <c>SPO1173</c>. An exception it throws reaches the caller unchanged.</remarks>
    SpoDataLayerTarget Resolve(SpoDataLayerRequest request);
}
