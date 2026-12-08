using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// The <c>read</c> and <c>scalar</c> routes (D-164, card P1.F26.8): get, query, load, refresh and the scalar terminals, run by the request's server
/// ObjectSpace through the read entries of Core. By the time an operation runs, the pipeline has checked the identity, the allowlist and
/// <see cref="PathCheck"/>; every row still passes the caller's row filters and field grants in the ObjectSpace, so a row or field the caller may not
/// read is as good as absent.
/// </summary>
/// <remarks>
/// <para>One row budget per answer (card P1.F26.19): <see cref="SpoMiddleTierOptions.MaxPageSize"/> rows, the rows of a load or of the includes
/// counted with the query's own. A query without a page size reads up to the budget and one row more, and fails with the limit error when that row
/// is there; a load or include reads at most one row past what is left. Either way an answer is complete or an error, never a silently shorter
/// list. A query may ask for one row past the budget (the look-ahead row of <c>ToPage</c>), which then is its budget.</para>
/// <para>Keyset paging (<c>Keyset</c>, card P1.F26.17) answers a page of at most the page size and a continuation signed with the data layer's cursor
/// keys, dated and bound to the query, the caller's scope and user id; a sort or filter through references joins the targets as a local query does.
/// Member-path projections (<c>Select</c>, card P1.F26.18) answer one value per path and row, bounded like rows (<c>MaxPageSize</c>, one row more is
/// the limit error), with every class on every path checked for read and every field for its grant. A scalar whose result does not fit its type answers <c>SPO1226</c>.</para>
/// </remarks>
internal sealed class ReadOperations(SpoMiddleTierOptions options, PathCheck check, TimeProvider time, RemoteAllowlist allowlist)
{
    public void Register(RemoteOperations operations)
    {
        operations.Set(RemoteRoute.Read, ReadAsync);
        operations.Set(RemoteRoute.Scalar, ScalarAsync);
    }

    internal static SpoObjectSpace SpaceOf(RemoteRequest request, RemoteAllowlist allowlist)
    {
        // Safe: the scoped ObjectSpace of the default layer is the Core ObjectSpace; the middle tier is the one caller that needs its server entries.
        var space = (SpoObjectSpace)request.Http.RequestServices.GetRequiredService<ISpoObjectSpace>();
        // Card P1.F26.45: application code that resolved the scoped ObjectSpace before the pipeline set the request's context (an authentication
        // handler, an authorization policy, the request authenticator) left one under another context in the scope. The request never runs on it.
        if (!ReferenceEquals(space.Context, request.Context))
            throw new InvalidOperationException(
                "The request's ObjectSpace was created before the middle tier set the request's context. Create an ObjectSpace of your own before then instead of resolving the scoped one.");
        space.RunningSide = SpoHookSide.Server;
        // Card P1.F26.28: SPO1191 tells that a row of that key exists in another class of the hierarchy, so it is answered only for a class the
        // caller may read (the row itself passes the caller's filters, tenant and company in the load); else the reference is empty as for a
        // key that no row holds. Card P1.F26.37: the same rule on every route, so a server hook or an action reading a mistyped derived reference
        // gets the error or the empty reference exactly as a read does; never more, since an uncaught SPO1191 would name a class the caller may not read.
        space.RevealsRowsOf = entity => allowlist.Allows(entity, SpoRemoteAccess.Read);
        return space;
    }

    private async ValueTask<byte[]> ReadAsync(RemoteRequest request, CancellationToken ct)
    {
        var space = SpaceOf(request, allowlist);
        SpoRemoteRows answer;
        switch (request.Body)
        {
            case SpoRemoteGet get:
                answer = await space.ServerGetAsync(true, get.Entity, get.Key, get.IncludeDeleted, ct).ConfigureAwait(false);
                break;
            case SpoRemoteQueryRead { Query: var query }:
                if (query.Terminal != SpoRemoteTerminal.List)
                    throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
                // The pipeline holds Take to MaxPageSize + 1; without one, the extra row tells a longer list from a complete one.
                var budget = Math.Max(options.MaxPageSize, query.Take ?? 0);
                answer = await space.ServerQueryAsync(true, Query(query) with { Take = query.Take ?? options.MaxPageSize + 1, RowBudget = budget }, ct).ConfigureAwait(false);
                break;
            case SpoRemoteLoad load:
                answer = await space.ServerLoadAsync(true, load, options.MaxPageSize, ct).ConfigureAwait(false);
                break;
            case SpoRemoteRefresh refresh:
                answer = await space.ServerRefreshAsync(true, refresh, ct).ConfigureAwait(false);
                break;
            default:
                throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        }
        return SpoWireJson.Write(answer, SpoWireJsonContext.Default.SpoRemoteRows);
    }

    private async ValueTask<byte[]> ScalarAsync(RemoteRequest request, CancellationToken ct)
    {
        var query = ((SpoRemoteScalar)request.Body).Query;
        if (query.Terminal == SpoRemoteTerminal.List || query.TerminalPath is { Count: > 1 })
            throw new SpoWireException(Core.Resources.WireMessages.WireMessageInvalid);
        var value = await SpaceOf(request, allowlist).ServerScalarAsync(true, Query(query), query.Terminal, query.TerminalPath is [var field] ? field : null, ct).ConfigureAwait(false);
        return SpoWireJson.Write(new SpoRemoteScalarAnswer { Value = SpoWireValue.From(value) }, SpoWireJsonContext.Default.SpoRemoteScalarAnswer);
    }

    // The checked query as the server entry takes it; what a later card builds is refused here, not half answered.
    private ServerQuery Query(SpoRemoteQuery query)
    {
        return new ServerQuery(
            query.Entity,
            query.Filter is { } filter ? check.ParseFilter(query.Entity, filter) : null,
            query.Sort,
            query.Skip, query.Take, query.IncludeDeleted, query.OnlyDeleted, query.Include,
            Cursor: query.Keyset ? new ServerCursor(query.After, time, options.CursorLifetime) : null,
            Select: query.Select,
            SelectExpressions: query.SelectExpressions?.Select(e => e is { } computed ? check.ParseComputed(query.Entity, computed) : null).ToList(),
            SortExpressions: query.Sort?.Any(static sort => sort.Expression is not null) == true
                ? query.Sort.Select(sort => sort.Expression is { } computed ? check.ParseSortExpression(query.Entity, computed) : null).ToList()
                : null);
    }
}
