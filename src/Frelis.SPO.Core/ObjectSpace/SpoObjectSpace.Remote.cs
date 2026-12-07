using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Remote mode (D-163, D-164, card P1.F26.1): the same ObjectSpace with its database part replaced by the operation seam. This card builds the
// model without a provider, the constructor, the session context, the refusals and the hook sides; the read and commit routes are cards 3 to 5 (reads in SpoObjectSpace.RemoteRead.cs, commit in SpoObjectSpace.RemoteCommit.cs)
// and fail closed with SPO1217 until then.
internal sealed partial class SpoObjectSpace
{
    private readonly ISpoRemoteOperations? remote;

    /// <summary>True for an ObjectSpace of a middle-tier client: it has no database and sends ObjectSpace operations through the seam.</summary>
    internal bool IsRemote => remote is not null;

    /// <summary>The session the server answered when this remote ObjectSpace was opened: its allowed companies and limits. Null for a local one.</summary>
    internal SpoRemoteSession? RemoteSession { get; private set; }

    /// <summary>
    /// The side this ObjectSpace runs lifecycle hooks for (D-78): <see cref="SpoHookSide.Both"/> for a local one, which runs every hook as
    /// before; <see cref="SpoHookSide.Client"/> for a remote one; <see cref="SpoHookSide.Server"/> for the one a server applies a change set in.
    /// </summary>
    internal SpoHookSide RunningSide { get; set; } = SpoHookSide.Both;

    /// <summary>
    /// On a server ObjectSpace: whether the caller may learn that a row of the class with this entity id exists (the class is exposed for read).
    /// A keyed reference load that finds a row of another class of a hierarchy (SPO1191) reveals it only then; otherwise the reference loads as
    /// empty, as for a key no row holds (card P1.F26.28). Unset on a server means never; a local ObjectSpace always reveals.
    /// </summary>
    internal Func<Guid, bool>? RevealsRowsOf { get; set; }

    private SpoObjectSpace(SpoModel model, ISpoRemoteOperations remote, SpoExecutionContext context, SpoRemoteSession session, SpoObjectSpaceOptions? options,
        bool asyncOnlyHost)
        : this(model, null, context, options, RemoteOpener.Instance)
    {
        this.remote = remote;
        RemoteSession = session;
        RunningSide = SpoHookSide.Client;
        ServerChangesSource = TakeRemoteServerChanges;
        IsBrowserHost = asyncOnlyHost;
    }

    /// <summary>
    /// Opens a remote ObjectSpace: asks the server for the session (once), checks that it fits the model and the requested companies, and builds
    /// the sealed context from it (D-164), with the application items the server shares (card P1.F26.45). Nothing else is sent. The client never
    /// chooses its context: tenant, companies and items come from the server's answer.
    /// </summary>
    /// <param name="async">Whether the caller is async; a sync open on a browser or mobile host is refused (SPO1091).</param>
    /// <param name="model">A client model (<see cref="SpoModel.IsRemote"/>).</param>
    /// <param name="remote">The operation seam.</param>
    /// <param name="companies">The selection of companies, the first being the current one; empty outside company mode.</param>
    /// <param name="options">Options; <see cref="SpoObjectSpaceOptions.Context"/> must be unset.</param>
    /// <param name="asyncOnlyHost">Whether sync calls are refused (browser, Android, iOS).</param>
    /// <param name="cancellationToken">Cancels the session call.</param>
    internal static async ValueTask<SpoObjectSpace> OpenRemoteAsync(bool async, SpoModel model, ISpoRemoteOperations remote, IReadOnlyList<Guid> companies,
        SpoObjectSpaceOptions? options, bool asyncOnlyHost, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(remote);
        ArgumentNullException.ThrowIfNull(companies);
        if (!model.IsRemote)
            throw new InvalidOperationException("A remote ObjectSpace needs a client model.");
        if (options?.Context is not null)
            throw Refused("SpoObjectSpaceOptions.Context");
        if (options is not null)
            SpoModel.Validate(options);
        if (!async && asyncOnlyHost)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.SyncCallInBrowser, CoreMessages.RemoteSyncCallOnMobile("the async form"));
        var session = await remote.OpenAsync(async, new SpoRemoteSessionRequest(), cancellationToken).ConfigureAwait(false);
        CheckSession(model, session, companies);
        var context = SpoRemoteContext.Create(session.UserId, session.Roles, session.TenantId, session.CompanyIds, SpoRemoteItems.Decode(session.Items));
        return new SpoObjectSpace(model, remote, context, session, options, asyncOnlyHost);
    }

    // The guard that the answer fits this client's model and its request: the fingerprint says the modes match, this checks the session's values.
    private static void CheckSession(SpoModel model, SpoRemoteSession session, IReadOnlyList<Guid> requested)
    {
        var fits = !string.IsNullOrWhiteSpace(session.UserId)
            && session.Roles.All(static role => !string.IsNullOrWhiteSpace(role))
            && session.TenantId != Guid.Empty
            && (model.TenantMode || session.TenantId is null)
            && session.CompanyIds.Distinct().Count() == session.CompanyIds.Count
            && session.CompanyIds.All(session.AllowedCompanyIds.Contains);
        if (fits && model.CompanyMode)
            fits = session.CompanyIds.SequenceEqual(requested);
        else if (fits)
            fits = session.CompanyIds.Count == 0;
        if (!fits)
            throw new SpoWireException(WireMessages.WireSessionInvalid);
    }

    // Hands the ObjectSpace's constructor something to hold: a remote ObjectSpace has no connection, and every path that would reach one
    // fails closed here with a typed error instead of a null reference.
    private sealed class RemoteOpener : ISpoConnectionOpener
    {
        public static RemoteOpener Instance { get; } = new();

        public ISpoConnection Open() => throw NotYet("a database call");

        public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => throw NotYet("a database call");

        public void Release()
        {
        }
    }

    private static SpoObjectSpaceException Refused(string member) =>
        new(SpoObjectSpaceException.RemoteRefused, CoreMessages.RemoteMemberRefused(member));

    private static SpoObjectSpaceException NotYet(string member) =>
        new(SpoObjectSpaceException.RemoteNotYet, CoreMessages.RemoteNotYet(member));

    /// <summary>The first statement of a member a remote ObjectSpace refuses: throws before the call is entered, so nothing is marked busy.</summary>
    private void RefuseRemote(string member)
    {
        if (remote is null)
            return;
        ObjectDisposedException.ThrowIf(disposed, this);
        throw Refused(member);
    }

    /// <summary>The first statement of a read or commit member whose route a later card builds.</summary>
    private void ThrowIfRemoteNotYet(string member)
    {
        if (remote is null)
            return;
        ObjectDisposedException.ThrowIf(disposed, this);
        throw NotYet(member);
    }

    /// <summary>
    /// Encodes a query of a remote ObjectSpace (card P1.F26.3): what the client cannot send is refused here (SPO1216, SPO1013), before anything
    /// is translated. Returns the plan the read route sends (card P1.F26.4), or null for a local ObjectSpace.
    /// </summary>
    private RemoteQueryPlan? RefuseRemoteQuery(Expression expression, string? cursor = null, int? pageSize = null)
    {
        if (remote is null)
            return null;
        ObjectDisposedException.ThrowIf(disposed, this);
        var plan = pageSize is { } size ? RemoteQueryEncoder.EncodePageAfter(expression, cursor, size, model.FindEntity) : RemoteQueryEncoder.Encode(expression, model.FindEntity);
        // Card P1.F5b.11: nothing about a non-persistent class goes over the wire.
        if (model.FindEntity(plan.EntityType) is { } info)
            RefuseNonPersistentStatement(info);
        return plan;
    }

    // ---- Hook sides (D-78): a hook runs where its side says; a local ObjectSpace runs them all ----

    /// <summary>The lifecycle hooks of a class that run in this ObjectSpace: all of them locally, else those of its side.</summary>
    private SpoHookMask HooksOf(EntityInfo info) => info.HooksFor(RunningSide);

    /// <summary>Whether the async form of a hook is the one to call: with a side that keeps only the sync form, the sync form runs.</summary>
    private bool CallsAsyncForm(bool async, EntityInfo info, SpoHookMask asyncBit) =>
        async && (RunningSide == SpoHookSide.Both || (HooksOf(info) & asyncBit) != 0);

    bool ISpoObjectOwner.RunsHook(SPOLiteObject entity, SpoHookMask hook) =>
        RunningSide == SpoHookSide.Both || model.FindEntity(entity.GetType()) is not { } info || (HooksOf(info) & hook) != 0;
}
