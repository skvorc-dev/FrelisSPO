using Frelis.SPO.Core.Model;

namespace Frelis.SPO.MiddleTier;

/// <summary>Prepares a model for a middle-tier server (D-164, card P1.F26.9).</summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SpoMiddleTierModelBuilderExtensions
{
    /// <summary>Adds the middle tier's request log to the model: the system table <c>spo_requests</c>, created by FrankenSPO's own migration stream <c>spo.middletier</c>.</summary>
    /// <param name="builder">The model builder of the model the server serves.</param>
    /// <returns><paramref name="builder"/>, for chaining.</returns>
    /// <remarks>
    /// <para>Experimental (D-64). Required for a server: <c>MapSpoMiddleTier</c> refuses a model without it (SPO1224). A remote client's model does not
    /// need it.</para>
    /// <para>The table holds one marker per committed or voided request id, keyed by tenant, user and request id, with the SHA-256 of the request body and the company selection,
    /// its time and the keys and entity ids of the rows the commit accepted, or, for a named server action, the action's result as JSON (which can hold
    /// values, so keep secrets out of it); a commit never stores a field value. Markers are purged after
    /// <see cref="SpoMiddleTierOptions.RequestLogRetention"/>. The model's fingerprint does not change: it covers the entities only.</para>
    /// <para>An existing database gets the table from the model's migrations (<c>Migrate</c>); <c>CreateOrCheck</c> creates it only in an empty
    /// database, and reports it as missing otherwise, as for any other system table.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    public static SpoModelBuilder UseMiddleTierRequestLog(this SpoModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.UseRemoteRequestLog();
    }
}
