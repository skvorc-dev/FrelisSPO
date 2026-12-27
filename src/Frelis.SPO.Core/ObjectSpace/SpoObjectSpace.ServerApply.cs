using System.Collections;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>What one entry of an applied change set did, or a row a server hook created (<see cref="Index"/> -1).</summary>
internal enum ServerAcceptedOperation
{
    Insert,
    Update,
    Delete,
    Restore,
    Link,
    Unlink,

    /// <summary>A row a server hook created; it is not an entry of the change set.</summary>
    Created,
}

/// <summary>One accepted entry: its index in the change set (-1 for a created row), the entity id, the key, what it did and whether anything was written.</summary>
/// <param name="Index">The entry's index in the change set, or -1 for a row a server hook created.</param>
/// <param name="Entity">The entity id the entry named (the concrete class of a created row).</param>
/// <param name="Key">The row's key; for a link entry the key of the link's first end.</param>
/// <param name="Operation">What the entry did.</param>
/// <param name="Written">False when the entry had nothing to write (its answer is <see cref="SpoRemoteEntryStatus.Unchanged"/>).</param>
internal readonly record struct ServerAcceptedEntry(int Index, Guid Entity, SpoKeyValue Key, ServerAcceptedOperation Operation, bool Written);

/// <summary>
/// What a pre-commit callback of a server apply gets (card P1.F26.6, for the request log of card P1.F26.9): the accepted entries, and the
/// connection and transaction of the commit, so that a marker row can be written in the same transaction. The transaction is not the
/// callback's to commit, roll back or dispose; a callback that throws rolls the whole commit back.
/// </summary>
/// <param name="Entries">Every entry of the change set by index, then the rows server hooks created.</param>
/// <param name="Connection">The commit's connection.</param>
/// <param name="Transaction">The commit's transaction, still open.</param>
internal sealed record ServerAccepted(IReadOnlyList<ServerAcceptedEntry> Entries, ISpoConnection Connection, ISpoTransaction Transaction);

// Server apply (card P1.F26.6, D-164 "Change set and answer"): a server ObjectSpace applies a client's change set as application code would, under
// the caller's context. The whole set is checked before any object is touched; every row it updates, deletes or restores is read by key under the
// caller's read filters first; the capture of server changes begins before the values are applied, and the bits of values equal to the client's are
// cleared behind the apply, so the answer carries only what the server itself set. The commit is the ordinary one (numbers, locks, server hooks, write
// gate); the answer is built and the pre-commit callback runs inside its transaction, just before it commits.
internal sealed partial class SpoObjectSpace
{
    // One entry of the change set, checked and decoded: the class, the key, the field values as CLR values and, once read or created, its object.
    private readonly record struct PendingRequestKey(int Index);

    private sealed class ApplyEntry(int index, SpoRemoteChange change, EntityInfo info, object key)
    {
        /// <summary>The content of the upload the entry names, until the new file takes it.</summary>
        public Files.StagedContent? Content { get; set; }

        public int Index { get; } = index;
        public SpoRemoteChange Change { get; } = change;
        public EntityInfo Info { get; } = info;
        public object KeyValue { get; } = key;
        public SpoKeyValue Key { get; } = new(key);
        public bool IsPendingInsert => Change is SpoChangeInsert && KeyValue is PendingRequestKey;

        public List<(int Column, object? Value)>? Fields { get; set; }
        public Tracked? Tracked { get; set; }

        // A link or unlink entry.
        public SchemaLink? Link { get; set; }
        public EntityInfo? TargetInfo { get; set; }
        public object? TargetKey { get; set; }
        public SPOLiteObject? Owner { get; set; }
        public SPOLiteObject? Target { get; set; }
        public bool LinkChanged { get; set; }
        // D-183 (2): the version the client read, kept when it is behind the row's and the entry sets only [SpoNotVersioned] properties. The
        // commit must then raise no version, and the answer gives the client its own version back, so its next full save still conflicts.
        public long? StaleVersion { get; set; }

        public bool IsRow => Change is not (SpoChangeLink or SpoChangeUnlink);

        public ServerAcceptedOperation Operation => Change switch
        {
            SpoChangeInsert => ServerAcceptedOperation.Insert,
            SpoChangeUpdate => ServerAcceptedOperation.Update,
            SpoChangeDelete => ServerAcceptedOperation.Delete,
            SpoChangeRestore => ServerAcceptedOperation.Restore,
            SpoChangeLink => ServerAcceptedOperation.Link,
            _ => ServerAcceptedOperation.Unlink,
        };
    }

    // The running apply, read by the commit path just before the transaction commits.
    private sealed class ServerApplyRun(List<ApplyEntry> entries, Func<ServerAccepted, CancellationToken, ValueTask>? preCommit)
    {
        public List<ApplyEntry> Entries { get; } = entries;
        public Func<ServerAccepted, CancellationToken, ValueTask>? PreCommit { get; } = preCommit;
        public HashSet<Tracked> Inserted { get; } = new(ReferenceEqualityComparer.Instance);
        public SpoRemoteCommitAnswer? Answer { get; set; }
        // Set where the commit starts to write the files' content: a cancellation before it has cost the server no write.
        public bool StagedOut { get; set; }
    }

    private ServerApplyRun? serverApply;

    /// <summary>
    /// Applies a client's change set on this server ObjectSpace and commits it (card P1.F26.6). Fails closed before any object is touched when an
    /// entry is malformed (SPO1200) or sets a field the server sets (SPO1218). A field the caller may not write is refused by the commit, as
    /// locally (<see cref="SpoAccessDeniedException"/> with <see cref="SpoAccessDeniedException.FieldNotGranted"/>), whatever its value; a row to update, delete or restore that
    /// is missing or hidden, or whose version moved, is the concurrency error (or the row-missing error without versioning), as a lost row is locally.
    /// </summary>
    /// <param name="async">Whether the caller is async.</param>
    /// <param name="set">The change set.</param>
    /// <param name="preCommit">Called inside the commit's transaction, after the writes and before it commits, with the accepted entries; not called when nothing is written.</param>
    /// <param name="ct">Cancels the call; the commit itself is not cancelled once it commits (D-29).</param>
    /// <param name="maxFailedCommitsPerUpload">How many commits that used an upload may fail for good before the upload is consumed (card P1.AUD.F11b).</param>
    /// <returns>One answer per entry by index, and the rows server hooks created, wire-ready and filtered by the caller's read access.</returns>
    internal async ValueTask<SpoRemoteCommitAnswer> ApplyChangeSetAsync(bool async, SpoChangeSet set, Func<ServerAccepted, CancellationToken, ValueTask>? preCommit,
        CancellationToken ct, int maxFailedCommitsPerUpload = 3)
    {
        ArgumentNullException.ThrowIfNull(set);
        ObjectDisposedException.ThrowIf(disposed, this);
        if (remote is not null || RunningSide != SpoHookSide.Server || block is not null || serverApply is not null || HasWork())
            throw new InvalidOperationException("A change set is applied on a fresh server ObjectSpace, outside a transaction block.");
        ct.ThrowIfCancellationRequested();
        // Card P1.F26.47: the client's audit texts pass the same check as the application's own, before anything is read or written. A server
        // hook that sets them during the commit overrides them.
        if (set.AuditReason is { } reason)
            AuditReason = reason;
        if (set.AuditCorrelationId is { } correlation)
            AuditCorrelationId = correlation;

        // 1. The whole set is checked before any object is touched and before any database call.
        List<ApplyEntry> entries;
        try
        {
            entries = CheckChangeSet(set);
        }
        catch (SpoAccessDeniedException denied) when (model.AuditTable is not null)
        {
            // D-92: refused before the commit that would record it, so it is recorded here, as a local save records it.
            await RecordRefusedChangeSetAsync(async, denied, ct).ConfigureAwait(false);
            throw;
        }
        List<Guid>? used = null; // the uploads taken out of their tables by this attempt
        ServerApplyRun? attempt = null;
        try
        {
            // 2. Every saved row an entry names is read by key under the caller's read filters; the versions are compared.
            await LoadApplyTargetsAsync(async, entries, ct);
            // Card P1.F5d.10: each upload the set names is taken out of its tables, if this caller may claim it.
            foreach (var entry in entries)
                if (entry.Change is SpoChangeInsert { Upload: { } upload })
                {
                    entry.Content = await OpenUploadAsync(entry.Info, upload, ct);
                    (used ??= []).Add(upload);
                }
            CheckFrozenSeries(entries);
            // D-180: the rows read above are loaded objects, so their backing-field references are filled, for the hooks of the apply.
            await FillApplyAsync(async, entries, ct);

            // 3. The baseline of the server changes: from here on every real slot write of these objects is recorded, sink or no sink.
            var capture = serverCapture ??= new ServerCapture();
            foreach (var entry in entries)
                if (entry.Tracked is { } tracked)
                    BeginApplyCapture(capture, tracked.Entity);

            var run = new ServerApplyRun(entries, preCommit);
            PreparePendingInserts(entries);
            // The generated-key inserts exist now, behind their AfterConstruction: a server hook of an earlier entry may change one of them.
            foreach (var entry in entries)
                if (entry.IsPendingInsert)
                    BeginApplyCapture(capture, entry.Tracked!.Entity); // Safe: PreparePendingInserts created every pending insert.
            try
            {
                foreach (var entry in entries)
                    await ApplyEntryAsync(async, entry, capture, run, ct);
            }
            catch (SpoAccessDeniedException denied) when (model.AuditTable is not null)
            {
                await RecordRefusedChangeSetAsync(async, denied, ct).ConfigureAwait(false);
                throw;
            }
            // The client sent keys: a reference set to a key has no target yet, and a new object none at all. Filled once every insert of
            // the set is tracked, so a reference to an object created in the same commit is that object (the identity map comes first).
            await FillApplyAsync(async, entries, ct);

            // 4. What the client sent is not a server change: the bits of values equal to the client's are cleared.
            foreach (var entry in entries)
                if (entry.Tracked is { } tracked && entry.Fields is not null && entry.Change is SpoChangeInsert or SpoChangeUpdate or SpoChangeDelete or SpoChangeRestore)
                    KeepServerSetBits(entry, tracked);

            // 5. The ordinary commit; the answer and the callback run inside its transaction (BeforeServerApplyCommitAsync).
            serverApply = attempt = run;
            await SaveCoreAsync(async, ct);
            return run.Answer ?? Unchanged(entries);
        }
        // Card P1.AUD.F11b: an attempt that took an upload's content out and failed for good counts against the upload, so one upload cannot make
        // the server write and delete its content again and again. The outcome of an uncertain commit is unknown, and a cancellation before the
        // stage-out cost nothing; neither counts.
        // The call scope of the commit has ended when this filter runs, so IsCancellation no longer knows the call's token: the commit recorded
        // its own classification (LastCommitWasCancelled); a failure before the commit is judged against the caller's token.
        catch (Exception failure) when (used is not null && failure is not SpoCommitUncertainException
            && (attempt?.StagedOut == true
                || !(attempt is not null ? LastCommitWasCancelled : failure is OperationCanceledException cancelled && ct.IsCancellationRequested && cancelled.CancellationToken == ct)))
        {
            await CountFailedUploadCommitsAsync(used, maxFailedCommitsPerUpload);
            throw;
        }
        finally
        {
            serverApply = null;
            EndServerCapture();
            foreach (var entry in entries)
                entry.Content?.Dispose(); // what a staged file did not take over
        }
    }

    // The refusal is what the caller must see: a database that cannot be opened for the entry is traced, as a failed audit write of a refusal is.
    private async ValueTask RecordRefusedChangeSetAsync(bool async, SpoAccessDeniedException denied, CancellationToken ct)
    {
        try
        {
            await EnsureOpenAsync(async, ct).ConfigureAwait(false);
            await RecordDeniedAsync(async, denied).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            model.Trace?.Error(SpoTraceEvent.CommandFailed, null, failure.GetType());
        }
    }

    private static SpoWireException EntryInvalid(int index) => new(WireMessages.WireChangeEntryInvalid(index));

    private static SpoFieldRefusedException FieldRefused(int index, EntityInfo info, int field) =>
        new(index, info.Metadata.Id.Value, info.Metadata.ClrName, field);

    // The structure of every entry: a known class with one key column, a key of its type, known fields once each that the client may set, the
    // version where versioning has one and nowhere else, a company the caller has, a known link. Nothing is read or touched here.
    private List<ApplyEntry> CheckChangeSet(SpoChangeSet set)
    {
        var entries = new List<ApplyEntry>(set.Entries.Count);
        var rows = new HashSet<(string, SpoKeyValue)>();
        var links = new HashSet<(string, SpoKeyValue, object)>();
        var uploads = new HashSet<Guid>();
        for (var index = 0; index < set.Entries.Count; index++)
        {
            var change = set.Entries[index] ?? throw EntryInvalid(index);
            var info = model.FindEntity(change.Entity);
            if (info is null || info.KeyColumns.Count != 1 || !(change is SpoChangeInsert ? info.IsUsable : info.IsReadable))
                throw EntryInvalid(index);
            var key = change switch
            {
                SpoChangeInsert when info.Metadata.KeyGeneratedByDatabase => change.Key.IsNull
                    ? new PendingRequestKey(index) : throw EntryInvalid(index),
                SpoChangeLink or SpoChangeUnlink => DecodeLinkKey(change.Key, info, index),
                _ => change.Key.ToClr(info.PropertyAt(info.KeyColumns[0])) ?? throw EntryInvalid(index),
            };
            var entry = new ApplyEntry(index, change, info, key);
            switch (change)
            {
                case SpoChangeInsert insert:
                    // The key is the client's: an empty Guid would be replaced here and an empty text identifies nothing (KEY-01).
                    if ((key is Guid guid && guid == Guid.Empty) || key is string { Length: 0 })
                        throw EntryInvalid(index);
                    if (insert.Company is { } company)
                    {
                        if (!model.CompanyMode || info.Table.CompanyColumn is null)
                            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotCompanyOwned, CoreMessages.NotCompanyOwned(info.Metadata.ClrName));
                        if (!rowScope.IsActive(company))
                            throw new SpoObjectSpaceException(SpoObjectSpaceException.CompanyNotActive, CoreMessages.CompanyNotActive(info.Metadata.ClrName));
                    }
                    entry.Fields = CheckFields(index, info, insert.Fields);
                    if (insert.Upload is not null && (model.FileUploads is null || !Files.FileOwnership.IsFile(new EntityId(RootIdOf(info)))))
                        throw EntryInvalid(index);
                    // An upload becomes one file; each entry that names it would copy the whole content before the commit refuses the second.
                    if (insert.Upload is { } upload && !uploads.Add(upload))
                        throw EntryInvalid(index);
                    break;
                case SpoChangeUpdate update:
                    CheckVersion(index, info, update.Version);
                    entry.Fields = CheckFields(index, info, update.Fields);
                    break;
                case SpoChangeDelete delete:
                    CheckVersion(index, info, delete.Version);
                    // Only a soft delete keeps a row the changed fields can go to (card P1.F26.28).
                    if (delete.Fields is { } deleted)
                        entry.Fields = info.HasSoftDelete ? CheckFields(index, info, deleted) : throw EntryInvalid(index);
                    break;
                case SpoChangeRestore restore:
                    CheckVersion(index, info, restore.Version);
                    if (!info.HasSoftDelete)
                        throw EntryInvalid(index);
                    if (restore.Fields is { } restored)
                        entry.Fields = CheckFields(index, info, restored);
                    break;
                case SpoChangeLink or SpoChangeUnlink:
                    var association = change is SpoChangeLink link ? link.Association : ((SpoChangeUnlink)change).Association;
                    var target = change is SpoChangeLink added ? added.Target : ((SpoChangeUnlink)change).Target;
                    // The entry names the end of the link's first column, as the client builds it.
                    var schema = model.Links.FirstOrDefault(l => string.Equals(l.AssociationName, association, StringComparison.Ordinal));
                    var first = schema is null ? null : model.FindEntity(schema.First.Id.Value);
                    var second = schema is null ? null : model.FindEntity(schema.Second.Id.Value);
                    if (schema is null || first is null || second is null || second.KeyColumns.Count != 1 || !model.ClassesOf(first).Contains(info))
                        throw EntryInvalid(index);
                    entry.Link = schema;
                    entry.TargetInfo = second;
                    entry.TargetKey = DecodeLinkKey(target, second, index);
                    if (!links.Add((association, entry.Key, entry.TargetKey)))
                        throw EntryInvalid(index);
                    break;
                default:
                    throw EntryInvalid(index);
            }
            if (entry.IsRow && !rows.Add((info.Identity, entry.Key)))
                throw EntryInvalid(index); // one entry per row, as the client sends them
            entries.Add(entry);
        }
        CheckPendingTargets(entries);
        return entries;
    }

    private static object DecodeLinkKey(SpoWireValue key, EntityInfo info, int index) =>
        info.Metadata.KeyGeneratedByDatabase && key.PendingKeyIndex() is { } pending ? new PendingRequestKey(pending)
            : key.ToClr(info.PropertyAt(info.KeyColumns[0])) ?? throw EntryInvalid(index);

    private void CheckPendingTargets(List<ApplyEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.Link is not null)
            {
                if (entry.KeyValue is PendingRequestKey owner)
                    Check(owner, entry.Info, entry.Index);
                if (entry.TargetKey is PendingRequestKey target)
                    Check(target, entry.TargetInfo, entry.Index);
            }
            if (entry.Fields is not { } fields)
                continue;
            foreach (var (column, value) in fields)
                if (value is PendingRequestKey field)
                    {
                    var type = entry.Info.PropertyAt(column).ReferencedType;
                    Check(field, type is null ? null : model.FindEntity(type), entry.Index);
                }
        }

        void Check(PendingRequestKey key, EntityInfo? expected, int index)
        {
            if ((uint)key.Index >= (uint)entries.Count || !entries[key.Index].IsPendingInsert
                || expected is null || !model.ClassesOf(expected).Contains(entries[key.Index].Info))
                throw EntryInvalid(index);
        }
    }

    // Create the generated-key instances before assigning any pending references. Indices never take part in the identity map or reach SQL.
    private void PreparePendingInserts(List<ApplyEntry> entries)
    {
        foreach (var entry in entries)
            if (entry.IsPendingInsert)
                entry.Tracked = TrackedOf(CreateCore(null, null, entry.Info));
        foreach (var entry in entries)
        {
            if (entry.Link is not null)
            {
                if (entry.KeyValue is PendingRequestKey owner)
                    entry.Owner = entries[owner.Index].Tracked!.Entity;
                if (entry.TargetKey is PendingRequestKey target)
                    entry.Target = entries[target.Index].Tracked!.Entity;
            }
            if (entry.Fields is not { } fields)
                continue;
            for (var i = 0; i < fields.Count; i++)
                if (fields[i].Value is PendingRequestKey reference)
                    fields[i] = (fields[i].Column, entries[reference.Index].Tracked!.Entity);
        }
    }

    private static bool SetsOnlyNotVersioned(EntityInfo info, List<(int Column, object? Value)>? fields) =>
        fields is { Count: > 0 } && fields.All(f => info.ColumnProperties[f.Column] is { IsNotVersioned: true });

    private static void CheckVersion(int index, EntityInfo info, long? version)
    {
        if (info.HasVersion != version.HasValue)
            throw EntryInvalid(index);
    }

    // A field the client may set: known, once, not a system field (numbers above 1000000: key, stamps, version, soft delete, tenant, company,
    // spo_type; a value type member's packed number is an application field, card P1.F26.21), not a sequential number, and with a setter. Decoded to its CLR value here (SPO1200 for a malformed value).
    // Whether the caller may write it is not asked here: the commit asks, behind the class's rights and on the rights as they are then
    // (SetApplyFieldsAsync marks every field an entry carries as written, so it is refused whatever its value, card P1.F26.20). An insert carries
    // only the fields the client's code set (AfterConstruction included), as locally only a field the code set counts as written (card
    // P1.F10.9); every other field keeps the value the new object has on the server, AfterConstruction's.
    private List<(int Column, object? Value)> CheckFields(int index, EntityInfo info, IReadOnlyList<SpoWireField> fields)
    {
        var decoded = new List<(int Column, object? Value)>(fields.Count);
        var seen = new HashSet<int>();
        foreach (var field in fields)
        {
            if (!seen.Add(field.Number))
                throw EntryInvalid(index);
            if (BaseFieldNumbers.IsSystem(field.Number))
                throw FieldRefused(index, info, field.Number);
            var column = info.FindColumnByNumber(field.Number);
            if (column < 0 || info.ColumnProperties[column] is not { } property)
                throw EntryInvalid(index);
            // Card P1.F5d.10: what a file row says about its content and its owner is the server's to say; a client that sends it is refused by
            // name, in front of the save guard that would stop it too.
            if (ServerOwned(info, column) || Files.FileOwnership.IsSetByServer(RootIdOf(info), field.Number) || property.SetValue is null)
                throw FieldRefused(index, info, field.Number);
            var value = model.HasGeneratedKeys && property.ReferencedType is { } target
                && model.FindEntity(target) is { Metadata.KeyGeneratedByDatabase: true } && field.Value.PendingKeyIndex() is { } pending
                ? new PendingRequestKey(pending) : field.Value.ToClr(property);
            decoded.Add((column, value));
        }
        return decoded;
    }

    // Reads every saved row the entries name, by key under the caller's read filters: deleted rows only for a restore. Rows the set inserts are
    // not read. A row that is missing, hidden or of another class is a lost row; a version that moved is a conflict.
    private async ValueTask LoadApplyTargetsAsync(bool async, List<ApplyEntry> entries, CancellationToken ct)
    {
        var inserted = new HashSet<(string, SpoKeyValue)>();
        foreach (var entry in entries)
            if (entry.Change is SpoChangeInsert)
                inserted.Add((entry.Info.Identity, entry.Key));

        var wanted = new Dictionary<(EntityInfo Info, bool HideDeleted), List<object>>();
        void Want(EntityInfo info, object key, bool hideDeleted)
        {
            if (key is PendingRequestKey || inserted.Contains((info.Identity, new SpoKeyValue(key))))
                return;
            if (!wanted.TryGetValue((info, hideDeleted), out var keys))
                wanted[(info, hideDeleted)] = keys = [];
            if (!keys.Contains(key))
                keys.Add(key);
        }
        foreach (var entry in entries)
            switch (entry.Change)
            {
                case SpoChangeInsert:
                    break;
                case SpoChangeLink or SpoChangeUnlink:
                    Want(entry.Info, entry.KeyValue, true);
                    Want(entry.TargetInfo!, entry.TargetKey!, true);
                    break;
                default:
                    Want(entry.Info, entry.KeyValue, entry.Change is not SpoChangeRestore);
                    break;
            }
        if (wanted.Count == 0)
            return;

        var found = new Dictionary<(EntityInfo Info, bool HideDeleted, SpoKeyValue Key), SPOLiteObject>();
        var nested = Enter(CallKind.Read, "ApplyChangeSet");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "ApplyChangeSetAsync").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            foreach (var ((info, hideDeleted), keys) in wanted)
            {
                var rows = await ReadByKeysAsync(async, info, info.Table.Columns[info.KeyColumns[0]].Name, keys, hideDeleted, ct, null);
                foreach (var row in rows)
                    // A row of a class below the one named is not the client's row: its fields are another class's.
                    if (row is SPOLiteObject entity && ReferenceEquals(InfoFor(entity.GetType()), info))
                        found[(info, hideDeleted, info.KeyOf(entity))] = entity;
            }

            foreach (var entry in entries)
            {
                switch (entry.Change)
                {
                    case SpoChangeInsert:
                        continue;
                    case SpoChangeLink or SpoChangeUnlink:
                        entry.Owner = FindLinkEnd(entry.Info, entry.Key);
                        entry.Target = FindLinkEnd(entry.TargetInfo!, new SpoKeyValue(entry.TargetKey!));
                        continue;
                }
                var info = entry.Info;
                if (!found.TryGetValue((info, entry.Change is not SpoChangeRestore, entry.Key), out var loaded))
                    throw info.HasVersion
                        ? new SpoConcurrencyException(info.Metadata.ClrName, entry.Key)
                        : new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), entry.Key);
                var tracked = TrackedOf(loaded);
                var version = entry.Change switch
                {
                    SpoChangeUpdate u => u.Version,
                    SpoChangeDelete d => d.Version,
                    SpoChangeRestore r => r.Version,
                    _ => null,
                };
                if (info.HasVersion && (long)info.OriginalValue(loaded, info.VersionColumn)! != version)
                    entry.StaleVersion = entry.Change is SpoChangeUpdate && SetsOnlyNotVersioned(info, entry.Fields)
                        ? version
                        : throw new SpoConcurrencyException(info.Metadata.ClrName, entry.Key, loaded);
                if (entry.Change is SpoChangeRestore && !loaded.SystemIsDeleted)
                    throw NotDeleted(tracked);
                entry.Tracked = tracked;
            }
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }

        // A link end the set inserts is created later; null here, found again when the entry is applied.
        SPOLiteObject? FindLinkEnd(EntityInfo info, SpoKeyValue key)
        {
            if (key.ValueAt(0) is PendingRequestKey || inserted.Contains((info.Identity, key)))
                return null;
            return found.TryGetValue((info, true, key), out var end)
                ? end
                : throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), key);
        }
    }

    // D-87: once a row has its number, the series fields it was taken for are the server's too. A value equal to the stored one changes nothing,
    // as locally (a field set back to what it was), so it is not refused (card P1.F26.24b).
    private static void CheckFrozenSeries(List<ApplyEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.Change is not (SpoChangeUpdate or SpoChangeDelete or SpoChangeRestore) || entry.Tracked is not { } tracked || entry.Fields is null)
                continue;
            var info = entry.Info;
            foreach (var sequential in info.Sequentials)
            {
                if (NumberOf(info.ValueOf(tracked.Entity, sequential.Column)) == 0)
                    continue;
                foreach (var (column, value) in entry.Fields)
                    if (sequential.SeriesColumns.Contains(column)
                        && !info.SameValue(column, info.ToStored(column, info.ValueOf(tracked.Entity, column)), info.ToStored(column, value)))
                        throw FieldRefused(entry.Index, info, info.PropertyAt(column).Number);
            }
        }
    }

    // Fills the backing-field references of the objects of the entries (D-180) as a load does: identity map first, then the keyed load under
    // the caller's row restrictions and field grants, so a target the caller may not read stays null and its stored key stays. It is no change
    // and marks no server bit. A model without the form costs nothing.
    private async ValueTask FillApplyAsync(bool async, List<ApplyEntry> entries, CancellationToken ct)
    {
        if (!FillsRelated)
            return;
        var owners = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var entry in entries)
        {
            if (entry.Tracked is { } tracked)
                owners.Add(tracked.Entity);
            if (entry.Owner is { } owner)
                owners.Add(owner);
            if (entry.Target is { } target)
                owners.Add(target);
        }
        var nested = Enter(CallKind.Read, "ApplyChangeSet");
        try
        {
            ct = await BeginReadCallAsync(nested, ct, async, "ApplyChangeSetAsync").ConfigureAwait(false);
            await FillAtLoadAsync(async, [.. owners], ct);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }

    private static void BeginApplyCapture(ServerCapture capture, SPOLiteObject entity)
    {
        if (entity.SpoHasServerCapture)
            return;
        entity.SpoBeginServerCapture();
        capture.Objects.Add(entity);
    }

    // Applies one entry as application code would: the generated setters with the server's hook sides, CreateObject with the client's key,
    // Delete, Restore, and the link collections.
    private async ValueTask ApplyEntryAsync(bool async, ApplyEntry entry, ServerCapture capture, ServerApplyRun run, CancellationToken ct)
    {
        switch (entry.Change)
        {
            case SpoChangeInsert insert:
            {
                var entity = entry.Tracked?.Entity ?? CreateCore(null, entry.Key, entry.Info);
                var tracked = TrackedOf(entity);
                entry.Tracked = tracked;
                run.Inserted.Add(tracked);
                // Behind AfterConstruction, which runs on both sides: what it set the client set too.
                BeginApplyCapture(capture, entity);
                await SetApplyFieldsAsync(async, entry, tracked, ct);
                if (insert.Company is { } company)
                    SetCompanyOf(entity, company);
                if (entry.Content is { } content && entity is Abstractions.Files.SpoFileBase file)
                {
                    // What the upload's row and content say, and the server's changes the client learns of.
                    file.MimeType = file.MimeType is { Length: > 0 } named ? named : content.MimeType;
                    file.SpoSetContent(content.Size, content.Sha256, string.Empty);
                    if (file is Abstractions.Files.SpoImage image)
                        image.SpoSetPixels(content.Width, content.Height);
                    (StagedFiles ??= new(ReferenceEqualityComparer.Instance))[file] = content;
                    ((fileWork ??= new()).Claims ??= []).Add(insert.Upload!.Value); // Safe: content only for an entry with an upload
                    entry.Content = null;
                }
                break;
            }
            case SpoChangeUpdate:
                await SetApplyFieldsAsync(async, entry, entry.Tracked!, ct);
                break;
            case SpoChangeDelete:
                // A soft delete writes the fields the client changed first with the mark, as a local soft delete of a changed object does.
                if (entry.Fields is not null)
                {
                    await SetApplyFieldsAsync(async, entry, entry.Tracked!, ct);
                    await FillApplyAsync(async, [entry], ct); // OnDeleting runs in Delete
                }
                Delete(entry.Tracked!.Entity);
                break;
            case SpoChangeRestore:
                // The other fields first, then the mark: one update, as a local Restore of a changed object writes it.
                if (entry.Fields is not null)
                    await SetApplyFieldsAsync(async, entry, entry.Tracked!, ct);
                Restore(entry.Tracked!.Entity);
                break;
            default:
                await ApplyLinkAsync(async, entry, ct);
                break;
        }
    }

    // A field the client sent is written even when its value equals the one the object holds (card P1.F26.28): the client sends a field whose bit
    // it holds, and locally a value set back keeps its bit and is written (D-106). The commit's field-access check reads the same bits, so it
    // also sees a new object's field sent with its default.
    private async ValueTask SetApplyFieldsAsync(bool async, ApplyEntry entry, Tracked tracked, CancellationToken ct)
    {
        var (info, entity) = (entry.Info, tracked.Entity);
        Dictionary<PropertyMetadata, (ValueTypeMetadata ValueType, object?[] Parts)>? members = null;
        var set = new List<(int Column, object? Value)>(entry.Fields!.Count);
        foreach (var (column, value) in entry.Fields!)
        {
            var property = info.PropertyAt(column);
            // A member of a complex value type is set with the value's other members below (card P1.F26.22). A value the caller may neither
            // read nor write cannot be built from them, so that one is refused here: on a row the caller reads, which shows it withheld already.
            if (ValueMemberNumbers.IsMember(property.Number) && info.Slots(entity)[column] is var held and >= 0 && entity.SpoIsNotGranted(held)
                && rowScope.Grants?.Of(info) is { } grants && grants.WriteDenied[column])
            {
                var operation = entry.Change switch
                {
                    SpoChangeInsert => SpoWriteOperation.Insert,
                    SpoChangeDelete => SpoWriteOperation.Delete,
                    SpoChangeRestore => SpoWriteOperation.Restore,
                    _ => SpoWriteOperation.Update,
                };
                throw await DeniedOnRowAsync(async, tracked, operation, SpoAccessDeniedException.FieldNotGranted, ct,
                    company: (entry.Change as SpoChangeInsert)?.Company);
            }
            if (info.CollectMember(entity, property, value, ref members))
            {
                set.Add((column, value));
                continue;
            }
            var stored = value;
            // A reference to an object this ObjectSpace tracks (one the set inserts) takes the object, so the insert order and the collections know it.
            if (value is not null and not SPOLiteObject && property.ReferencedType is { } targetType && model.FindEntity(targetType) is { } target
                && map.TryGetValue((target.Identity, new SpoKeyValue(value)), out var known) && !known.Forgotten && targetType.IsInstanceOfType(known.Entity))
                stored = known.Entity;
            property.SetValue!(entity, stored); // Safe: CheckFields refused a property without a setter.
            set.Add((column, stored));
        }
        EntityInfo.SetMembers(entity, members);
        var slots = info.Slots(entity);
        // The setter found the value equal, so the value it was given is the current one.
        foreach (var (column, value) in set)
            if (slots[column] is var slot and >= 0)
                entity.SpoMarkWritten(slot, value);
    }

    // A many-to-many link through the link collection of the first end: added only when it is not there yet, removed only when it is.
    private async ValueTask ApplyLinkAsync(bool async, ApplyEntry entry, CancellationToken ct)
    {
        var link = entry.Link!;
        var owner = entry.Owner ?? Inserted(entry.Info, entry.Key);
        var target = entry.Target ?? Inserted(entry.TargetInfo!, new SpoKeyValue(entry.TargetKey!));
        var property = link.FirstEnd.Name;
        // Safe: the first end of a link is a collection, and the getter of a collection property creates it.
        var collection = (SpoCollection)link.FirstEnd.GetValue(owner)!;
        if (!collection.IsLoaded && TryTracked(owner, out var ownerTracked) && !ownerTracked.IsNew)
        {
            if (async)
                await owner.SpoLoadNavigationAsync(property, ct);
            else
                owner.SpoLoadNavigation(property);
        }
        var present = false;
        foreach (var item in (IEnumerable)collection)
            if (ReferenceEquals(item, target))
            {
                present = true;
                break;
            }
        var add = entry.Change is SpoChangeLink;
        // The set may delete the other end in front of this entry, and a load leaves a marked object out: the link the client removed is
        // still there, so its removal is recorded all the same.
        present |= !add && TryTracked(target, out var end) && end.PendingDelete;
        if (add && present)
        {
            // A link the client added that is stored already (another ObjectSpace stored it meanwhile): its insert is written as locally, so the
            // commit fails with the provider's unique violation (card P1.F26.28). The collections hold it already.
            ((ISpoObjectOwner)this).OnLinkChanged(owner, property, target, true);
            entry.LinkChanged = true;
            return;
        }
        if (present == add)
            return; // nothing to do: the answer is unchanged
        ((ISpoObjectOwner)this).OnLinkChanged(owner, property, target, add);
        var other = target.SpoFindCollectionCore(link.AssociationName);
        if (add)
        {
            collection.SpoItemJoined(target);
            other?.SpoItemJoined(owner);
        }
        else
        {
            collection.SpoItemLeft(target);
            other?.SpoItemLeft(owner);
        }
        entry.LinkChanged = true;

        SPOLiteObject Inserted(EntityInfo info, SpoKeyValue key) =>
            map.TryGetValue((info.Identity, key), out var tracked) ? tracked.Entity
                : throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(info.Metadata.ClrName), key);
    }

    // Keeps the bit of a slot the apply wrote only where the value now differs from what the client sent, or the client did not send it (a value
    // an OnChanged hook set): a fresh mask, with those bits set again.
    private static void KeepServerSetBits(ApplyEntry entry, Tracked tracked)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        var slots = info.Slots(entity);
        var sent = new Dictionary<int, object?>(entry.Fields!.Count);
        foreach (var (column, value) in entry.Fields!)
            sent[column] = value is SPOLiteObject ? value : info.ToStored(column, value);
        List<int>? kept = null;
        for (var column = 0; column < slots.Length; column++)
        {
            var slot = slots[column];
            if (slot < 0 || !entity.SpoIsServerChanged(slot))
                continue;
            if (sent.TryGetValue(column, out var client) && !entity.SpoIsNotGranted(slot) && !entity.SpoIsDelayedUnloaded(slot)
                && (client is SPOLiteObject ? ReferenceEquals(HeldTarget(info, entity, column), client)
                    : info.SameValue(column, info.ToStored(column, info.ValueOf(entity, column)), client)))
                continue;
            (kept ??= []).Add(slot);
        }
        entity.SpoBeginServerCapture();
        if (kept is not null)
            foreach (var slot in kept)
                entity.SpoMarkServer(slot);
    }

    // Inside the commit's transaction, behind the writes and before it commits: the answer from the written rows and their captured bits, then
    // the callback. Values are read now, before any after-commit hook can change an object in memory.
    private async ValueTask BeforeServerApplyCommitAsync(bool async, List<(Tracked Tracked, long? Version, SpoChangeOperation Operation)> pending,
        ISpoTransaction transaction, CancellationToken ct)
    {
        var run = serverApply!;
        var written = new Dictionary<Tracked, (long? Version, SpoChangeOperation Operation)>(ReferenceEqualityComparer.Instance);
        foreach (var (tracked, version, operation) in pending)
            written[tracked] = (version, operation);
        var seam = IsSystem ? null : rowScope.Seam;

        var answers = new List<SpoRemoteEntryAnswer>(run.Entries.Count);
        var accepted = new List<ServerAcceptedEntry>(run.Entries.Count);
        foreach (var entry in run.Entries)
        {
            var id = entry.Info.Metadata.Id.Value;
            if (!entry.IsRow)
            {
                answers.Add(new SpoRemoteEntryAnswer { Index = entry.Index, Status = entry.LinkChanged ? SpoRemoteEntryStatus.Saved : SpoRemoteEntryStatus.Unchanged });
                var ownerKey = entry.KeyValue is PendingRequestKey && entry.Owner is { } owner ? ResultKeyOf(TrackedOf(owner)) : entry.Key;
                accepted.Add(new ServerAcceptedEntry(entry.Index, id, ownerKey, entry.Operation, entry.LinkChanged));
                continue;
            }
            var tracked = entry.Tracked!;
            if (!written.TryGetValue(tracked, out var row))
            {
                answers.Add(new SpoRemoteEntryAnswer { Index = entry.Index, Status = SpoRemoteEntryStatus.Unchanged });
                var unwrittenKey = ResultKeyOf(tracked);
                accepted.Add(new ServerAcceptedEntry(entry.Index, id, unwrittenKey, entry.Operation, false));
                continue;
            }
            accepted.Add(new ServerAcceptedEntry(entry.Index, id, tracked.Key, entry.Operation, true));
            var info = tracked.Info;
            // A server hook changed a versioned property of an object the client read at an older version: the client did not see that row.
            if (entry.StaleVersion is not null && row.Version is not null)
                throw new SpoConcurrencyException(info.Metadata.ClrName, entry.Key, tracked.Entity);
            var hardRemoved = row.Operation == SpoChangeOperation.Purged || (row.Operation == SpoChangeOperation.Deleted && !info.HasSoftDelete);
            if (hardRemoved)
                answers.Add(new SpoRemoteEntryAnswer { Index = entry.Index, Status = SpoRemoteEntryStatus.Saved }); // a hard delete or purge has no row left
            else if (!ReadableAsServerChange(tracked, row.Operation, seam))
                answers.Add(new SpoRemoteEntryAnswer { Index = entry.Index, Status = SpoRemoteEntryStatus.SavedHidden });
            else
            {
                var (fields, withheld) = ApplyAnswerFields(tracked);
                // The company a new row was stamped with goes back to the client (card P1.F26.35), so its GetCompanyOf is local.
                var company = row.Operation == SpoChangeOperation.Added && model.CompanyMode && info.Table.CompanyColumn is not null
                    ? await CompanyOfAsync(async, info, tracked.Entity, 0, ct)
                    : null;
                answers.Add(new SpoRemoteEntryAnswer
                {
                    Index = entry.Index,
                    Status = SpoRemoteEntryStatus.Saved,
                    Row = new SpoRemoteRow
                    {
                        Key = SpoWireValue.From(tracked.Key.ValueAt(0)),
                        Company = company,
                        Version = info.HasVersion ? entry.StaleVersion ?? row.Version ?? tracked.Entity.SystemVersion : null,
                        Fields = fields,
                        Withheld = withheld,
                    },
                });
            }
        }

        // Rows a server hook created: every insert of the commit that is not an entry of the set, each as a read row (card P1.F26.21): every field the
        // caller may read, the others withheld, the company, and the concrete entity id.
        List<SpoRemoteRow>? created = null;
        foreach (var (tracked, version, operation) in pending)
        {
            if (operation != SpoChangeOperation.Added || run.Inserted.Contains(tracked))
                continue;
            var info = tracked.Info;
            accepted.Add(new ServerAcceptedEntry(-1, info.Metadata.Id.Value, tracked.Key, ServerAcceptedOperation.Created, true));
            if (!ReadableAsServerChange(tracked, operation, seam))
                continue;
            var read = await ServerRowOfAsync(async, info, tracked.Entity, ct);
            (created ??= []).Add(read with { Entity = info.Metadata.Id.Value, Version = info.HasVersion ? version : null });
        }

        run.Answer = new SpoRemoteCommitAnswer { Entries = answers, Created = created };
        if (run.PreCommit is { } callback)
        {
            TraceRequestLog(Diagnostics.SpoTraceOperation.Insert); // the pre-commit callback writes the request log's marker
            await callback(new ServerAccepted(accepted, connection, transaction), ct);
        }
    }

    // The values of a saved entry's row the answer carries: those the server set (the captured bits behind the apply); never the key or the version.
    // A field the server set that the caller may not read is withheld (card P1.F26.21): its number is listed instead of its value, so the client
    // marks it not granted rather than keeping the value it sent. Stored values, references as keys.
    private (List<SpoWireField> Fields, List<int>? Withheld) ApplyAnswerFields(Tracked tracked)
    {
        var (info, entity) = (tracked.Info, tracked.Entity);
        var grants = IsSystem ? null : rowScope.Grants?.Of(info);
        var slots = info.Slots(entity);
        var fields = new List<SpoWireField>();
        List<int>? withheld = null;
        for (var column = 0; column < info.ColumnProperties.Count; column++)
        {
            if (info.ColumnProperties[column] is not { } property || info.IsKeyColumn(column) || column == info.VersionColumn)
                continue;
            var slot = slots[column];
            if (slot < 0 || !entity.SpoIsServerChanged(slot))
                continue;
            if ((grants is not null && grants.ReadDenied[column]) || entity.SpoIsNotGranted(slot) || entity.SpoIsDelayedUnloaded(slot))
                (withheld ??= []).Add(property.Number);
            else
                fields.Add(new SpoWireField(property.Number, WireValueOf(info, entity, column)));
        }
        return (fields, withheld);
    }

    // Nothing was written: no transaction ran, and every entry is accepted as unchanged.
    private static SpoRemoteCommitAnswer Unchanged(List<ApplyEntry> entries) =>
        new() { Entries = [.. entries.Select(e => new SpoRemoteEntryAnswer { Index = e.Index, Status = SpoRemoteEntryStatus.Unchanged })] };
}
