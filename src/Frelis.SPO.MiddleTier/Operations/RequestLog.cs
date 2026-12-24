using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>The key of a marker: the caller's tenant (the empty Guid without one), user id and request id (D-164 (4)).</summary>
internal readonly record struct RequestKey(Guid Tenant, string User, Guid Request);

/// <summary>A marker as read back: void or committed, the body hash of a committed request, the entries a commit accepted, and for a named server
/// action (card P1.F26.11) its name and serialized result.</summary>
internal sealed record RequestMarker(bool Void, string? BodyHash, IReadOnlyList<RequestLogEntry> Accepted, string? ActionName = null, string? ActionResult = null);

/// <summary>One accepted entry of a committed request, as the marker keeps it: keys and entity ids only, never a field value.</summary>
/// <param name="Index">The entry's index in the change set, or -1 for a row a server hook created.</param>
/// <param name="Entity">The entity id.</param>
/// <param name="Key">The row's key; for a link entry the key of the link's first end.</param>
/// <param name="Operation">What the entry did.</param>
/// <param name="Written">False when the entry had nothing to write.</param>
internal sealed record RequestLogEntry(int Index, Guid Entity, SpoWireValue Key, ServerAcceptedOperation Operation, bool Written);

/// <summary>The JSON form of the accepted entries in the marker's <c>accepted</c> column; source-generated, no reflection.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(List<RequestLogEntry>))]
[JsonSerializable(typeof(SpoWireValue))]
internal sealed partial class RequestLogJsonContext : JsonSerializerContext;

/// <summary>
/// The request log of the middle tier (D-164 (4), card P1.F26.9) over the system table <c>spo_requests</c>: the committed marker written inside a
/// commit's transaction, the read by key, the void marker of <c>outcome</c>, and the purge of markers past <see cref="SpoMiddleTierOptions.RequestLogRetention"/>.
/// </summary>
/// <remarks>
/// Every read and write goes by the full key through the connection's parameterized row calls; the caller's filters do not apply, because the key
/// carries the caller's tenant and user. A unique-key violation of an insert means a marker with that key exists: the commit's transaction rolls back,
/// and the caller reads the marker that won.
/// </remarks>
internal sealed class RequestLog(SpoMiddleTierOptions options, IServiceProvider services)
{
    /// <summary>The most markers one purge transaction deletes.</summary>
    internal const int PurgeBatch = 500;

    private const string PurgeUser = "spo.middletier.purge";

    // The tenant and company of the purge's ObjectSpace in tenant or company mode: an id no tenant or company has, so its row scope sees nothing.
    // The purge reads and deletes markers only, by key through the request log entry, never through that scope.
    internal static readonly Guid PurgeScope = Guid.Parse("019ab5e2-7c00-7d1e-9f00-5c0de0fa11ed");

    /// <summary>The marker key of a request id for the request's caller.</summary>
    /// <remarks>The user is kept as the lowercase hex SHA-256 of its UTF-8 text: any length fits, the identity is not at rest, and a database collation
    /// that ignores case cannot make two users share a marker.</remarks>
    public static RequestKey KeyOf(RemoteRequest request, Guid requestId)
    {
        // Safe: the pipeline refuses an identity without a user id before any operation runs.
        return new RequestKey(request.Identity.TenantId ?? Guid.Empty, HashUser(request.Identity.UserId!), requestId);
    }

    /// <summary>The user column of a marker: the lowercase hex SHA-256 of the user id's UTF-8 bytes (ordinal, so "Bob" and "bob" differ).</summary>
    internal static string HashUser(string userId) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(userId)));

    /// <summary>The marker of a key, or null when there is none.</summary>
    public static Task<RequestMarker?> ReadAsync(SpoObjectSpace space, RequestKey key, CancellationToken ct) =>
        space.RunOnRequestLogAsync(true, false, async (connection, _, token) =>
            Parse(await connection.ReadRowAsync(TableOf(space), KeyValue(key), token).ConfigureAwait(false)), ct);

    /// <summary>Writes the committed marker inside the commit's transaction; a marker with the same key makes it throw, which rolls the commit back.</summary>
    public static async ValueTask WriteCommittedAsync(ServerAccepted accepted, SchemaTable table, RequestKey key, string bodyHash, DateTime created, CancellationToken ct)
    {
        var entries = accepted.Entries.Select(static e => new RequestLogEntry(e.Index, e.Entity, SpoWireValue.From(e.Key.Values[0]), e.Operation, e.Written)).ToList();
        var json = JsonSerializer.Serialize(entries, RequestLogJsonContext.Default.ListRequestLogEntry);
        await accepted.Connection.InsertAsync(accepted.Transaction, table, [key.Tenant, key.User, key.Request, RequestTable.Committed, bodyHash, created, json, null, null], ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the marker of a named server action inside the action's <c>ExecuteInTransaction</c> block (card P1.F26.11): its name, the body hash
    /// and the serialized result, which a repeat answers from. A marker with the same key makes it throw, which rolls the action back.
    /// </summary>
    public static Task WriteActionAsync(SpoObjectSpace space, RequestKey key, string action, string bodyHash, string result, CancellationToken ct)
    {
        var table = TableOf(space);
        var created = space.RequestLogNow;
        return space.RunInBlockOnRequestLogAsync((connection, transaction, token) =>
            connection.InsertAsync(transaction, table, [key.Tenant, key.User, key.Request, RequestTable.Action, bodyHash, created, null, action, result], token), ct);
    }

    /// <summary>Writes a void marker in a transaction of its own: true when written, false when a marker with the key exists already.</summary>
    public static async Task<bool> TryWriteVoidAsync(SpoObjectSpace space, RequestKey key, CancellationToken ct)
    {
        var table = TableOf(space);
        var created = space.RequestLogNow;
        try
        {
            return await space.RunOnRequestLogAsync(true, true, async (connection, transaction, token) =>
            {
                // Safe: a transactional run always passes its transaction.
                await connection.InsertAsync(transaction!, table, [key.Tenant, key.User, key.Request, RequestTable.Void, null, created, null, null, null], token).ConfigureAwait(false);
                return true;
            }, ct, SpoTraceOperation.Insert).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // The insert lost to a marker written meanwhile (a commit, or another outcome); any other failure is not hidden.
            if (await ReadAsync(space, key, ct).ConfigureAwait(false) is not null)
                return false;
            throw;
        }
    }

    /// <summary>The model's clock, which the purge timer runs on; null when no default data layer is registered (the routes refuse to map then).</summary>
    internal TimeProvider? Clock => TryDefinition()?.Options.TimeProvider;

    /// <summary>Deletes every marker created before <paramref name="now"/> minus the retention and the accepted request-id skew, in batches of <see cref="PurgeBatch"/>; returns how many.</summary>
    internal async Task<int> PurgeAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (TryDefinition() is not { Options.RemoteRequestLog: true } definition)
            return 0;
        // A marker is no tenant's row: the purge runs across tenants, by key, outside any row scope. It needs no system ObjectSpace (a layer may
        // forbid those): an ordinary one of its own context, which can read no application row, gives it the connection.
        var context = SpoExecutionContext.Create(b =>
        {
            b.UserId = PurgeUser;
            if (definition.Options.TenantMode)
                b.TenantId = PurgeScope;
            if (definition.Options.CompanyMode)
            {
                b.CurrentCompanyId = PurgeScope;
                b.ActiveCompanyIds.Add(PurgeScope);
            }
        });
        var created = services.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        await using var disposing = created.ConfigureAwait(false);
        // Safe: the default data layer's ObjectSpace is the Core ObjectSpace, as for every operation.
        var space = (SpoObjectSpace)created;
        var table = TableOf(space);
        // An id may be made up to the accepted skew ahead of the clock, which keeps it fresh that much past its marker's creation plus the
        // retention: the marker is kept as long, so a purged marker's id is refused (SPO1239) and never runs again.
        // In whole microseconds, as the markers are written: a finer time is refused by a database that keeps microseconds.
        var cutoff = SpoObjectSpace.WholeMicroseconds((now - options.RequestLogRetention - Pipeline.RemotePipeline.RequestIdFutureSkew).UtcDateTime);
        var query = new SpoQuery(table, new SpoComparisonPredicate(RequestTable.Created, SpoComparisonOperator.LessThan, cutoff),
            [new SpoOrdering(RequestTable.Created, false)], null, PurgeBatch, [RequestTable.TenantId, RequestTable.UserId, RequestTable.RequestId]);
        var total = 0;
        while (true)
        {
            var removed = await space.RunOnRequestLogAsync(true, true, async (connection, transaction, token) =>
            {
                var rows = await connection.QueryAsync(query, token).ConfigureAwait(false);
                foreach (var row in rows)
                    // Safe: the key columns are not null, and a transactional run always passes its transaction.
                    await connection.DeleteAsync(transaction!, table, new SpoKeyValue(row[0]!, row[1]!, row[2]!), null, null, token).ConfigureAwait(false);
                return rows.Count;
            }, ct, SpoTraceOperation.Delete).ConfigureAwait(false);
            total += removed;
            if (removed < PurgeBatch)
                return total;
        }
    }

    private Core.Model.SpoModelDefinition? TryDefinition() =>
        services.GetService<SpoHostingRegistrations>()?.Layers.FirstOrDefault(static l => l.Name is null)?.Definition;

    // Safe to call only on a model with the log: MapSpoMiddleTier refuses a model without it, and RunOnRequestLogAsync checks it again.
    private static SchemaTable TableOf(SpoObjectSpace space) =>
        space.RequestLogTable ?? throw new InvalidOperationException("The served model has no request log.");

    private static SpoKeyValue KeyValue(RequestKey key) => new(key.Tenant, key.User, key.Request);

    // Columns in the table's order: tenant, user, request, state, body hash, created, accepted, action name, action result.
    private static RequestMarker? Parse(IReadOnlyList<object?>? row)
    {
        if (row is null)
            return null;
        var state = Convert.ToInt32(row[3], CultureInfo.InvariantCulture);
        var accepted = row[6] is string { Length: > 0 } json
            ? JsonSerializer.Deserialize(json, RequestLogJsonContext.Default.ListRequestLogEntry) ?? []
            : [];
        return new RequestMarker(state == RequestTable.Void, row[4] as string, accepted, row[7] as string, row[8] as string);
    }
}
