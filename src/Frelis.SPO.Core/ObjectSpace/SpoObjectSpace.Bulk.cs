using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.PersonalData;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// ExecuteUpdate and ExecuteDelete (D-118 (4), D-137, card P1.F22.1): one set-based statement through the row-scope pipeline.
internal sealed partial class SpoObjectSpace
{
    private const SpoHookMask SaveHooks = SpoHookMask.OnSaving | SpoHookMask.OnSavingAsync | SpoHookMask.OnSavingServer | SpoHookMask.OnSavingServerAsync
        | SpoHookMask.OnSaved | SpoHookMask.OnSavedAsync;

    private const SpoHookMask RemoveHooks = SpoHookMask.OnDeleting | SpoHookMask.OnDeletingAsync | SpoHookMask.OnDeleted | SpoHookMask.OnDeletedAsync;

    /// <summary>
    /// Runs one bulk statement at once, in its own transaction or behind a savepoint of the open block, and returns the rows it changed.
    /// </summary>
    /// <remarks>
    /// Tracked objects are not refreshed: an object whose row the statement changed fails its next commit with the concurrency error
    /// (its version moved), when it has a version. The statement never joins a commit.
    /// </remarks>
    internal async Task<int> ExecuteBulkAsync<T>(bool async, Type entityType, Expression expression, SpoSetBuilder<T>? set, bool purge, CancellationToken ct) where T : class
    {
        var call = set is null ? "ExecuteDelete" : "ExecuteUpdate";
        RefuseRemote(call);
        RefuseNested(call);
        var nested = Enter(CallKind.Change, call);
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, call + "Async").ConfigureAwait(false);
            await EnsureOpenAsync(async, ct);
            RefuseAllTenants();
            expression = BulkTranslator.StripWithoutHooks(expression, out var withoutHooks);
            BulkTranslator.CheckShape(expression);
            var info = QueryableInfo(entityType);
            if (info.IsView)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.ViewReadOnly, CoreMessages.ObjectSpaceViewReadOnly(info.Metadata.ClrName, call));
            if (purge)
            {
                // Only rows that are already soft-deleted may go for good, so the query must say OnlyDeleted.
                if (!info.HasSoftDelete)
                    throw SpoQueryNotSupportedException.ForNoSoftDelete("ExecuteDelete(purge)", info.Metadata.ClrName);
                if (!BulkTranslator.Has(expression, nameof(SpoQueryableExtensions.OnlyDeleted)))
                    throw SpoQueryNotSupportedException.ForOperator("ExecuteDelete(purge) without OnlyDeleted");
            }
            var operation = set is null ? (purge ? SpoWriteOperation.Purge : SpoWriteOperation.Delete) : SpoWriteOperation.Update;
            int affected;
            // The re-check inside the statement's transaction may find newer rules than the ones the statement was built with; then it is built again.
            // Each further round needs another change of the rules, so this ends.
            while (true)
            {
                var decidedOn = securityAnswersForgotten;
                var (query, _, _, _, _, _, _, _, ignored, _) = QueryTranslator.Translate(expression, info, (connection as ISqlDialectProvider)?.Dialect, InfoFor, this, model.FindEntity);
                // Card P1.F18.2: a bulk statement names one table; a reference path would need a join it cannot carry.
                if (query.References is { Count: > 0 } paths)
                    throw SpoQueryNotSupportedException.ForOperator(paths[0].Path);
                RefuseBulk(info, set is null, purge, withoutHooks);
                IgnoreFilters(info, ignored);
                if (connection is not IBulkConnection bulk)
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, "provider"));

                var references = new List<(EntityInfo Target, object Key)>();
                var sets = set is null ? null : BulkTranslator.Sets(set, info, model.FindEntity, references);
                // D-135: FrankenSPO never writes a column the database fills, in a set statement either.
                if (sets is not null && sets.Any(a => info.Table.Columns.Any(c => c.IsDatabaseFilled && c.Name == a.Column)))
                    throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, "database value"));
                if (sets is not null)
                {
                    RefuseProtectedSets(info, sets);
                    RefuseTooLongSets(info, sets);
                    RefuseUnfitCopies(info, sets);
                }
                // The gates answer for the set first, then the field-access checks run over the statement as it will be sent, extra filters included.
                SpoPredicate? where;
                try
                {
                    where = AskBulkGates(info, operation, sets, query.Where);
                    CheckBulkFields(info, sets, where);
                }
                catch (Exception refused) when (GuardedContext is not null && refused is SpoAccessDeniedException or SpoFieldNotGrantedException)
                {
                    // The rights may have changed since they were read: asked again when the stored ones are newer.
                    if (await RightsChangedAsync(async, decidedOn, ct))
                        continue;
                    throw;
                }
                RefuseRowRuleSets(info, sets);
                // D-92, card P1.F22.3: what the statement changes is audited row by row, or the call is refused before any SQL. Taken before the
                // statement adds its stamps to the assignments.
                var audit = PlanBulkAudit(info, purge, sets, set?.Entries);
                var command = BuildBulk(info, where, sets, purge);
                (List<string> Names, int Key, int Version, int Company, int Owner)? auditColumns = null;
                if (audit is not null)
                {
                    // A statement that touches other tables of a hierarchy cannot return every row's key from one table.
                    if (command.Leading.Count > 0)
                        UnauditedWriteGuard.Refuse(model, [info]);
                    var columns = BulkAuditColumns(info, command, audit, model.CompanyMode);
                    auditColumns = columns;
                    command = command with { Returning = columns.Names };
                }
                await CheckBulkProcessingRestrictionsAsync(async, info, operation, command, useCache: true, ct);
                Checkpoint(ct); // a statement boundary (D-81)
                TraceAs(set is null ? SpoTraceOperation.Delete : SpoTraceOperation.Update, info);
                try
                {
                    // What depends on stored data is asked inside the statement's transaction, on what is stored there now.
                    async Task CheckStoredAsync()
                    {
                        await CheckBulkReferencesAsync(async, info, references, ct);
                        await CheckBulkProcessingRestrictionsAsync(async, info, operation, command, useCache: false, ct);
                        // The questions above are queries; what follows is the statement itself again.
                        TraceAs(set is null ? SpoTraceOperation.Delete : SpoTraceOperation.Update, info);
                    }
                    affected = await RunBulkAsync(async, bulk, info, command, audit, auditColumns, decidedOn, CheckStoredAsync, ct);
                    break;
                }
                catch (RulesChangedException)
                {
                    // Its transaction (or savepoint) is undone and nothing was written: decided again on the rules as they are now.
                }
            }
            // Card P1.CR.15: the sinks hear of a change that stands, whatever a BulkExecuted handler does. Inside a block the statement is only
            // a savepoint: the sinks are told with the block's commit (and of nothing it undoes), as for the commits inside it.
            var tell = model.SecurityChangeSinks.Count > 0 && info.Metadata.SecurityRelevant && affected > 0;
            if (tell && block is { } running)
            {
                if (!(running.Top.SecurityTypes ??= []).Contains(info.Metadata))
                    running.Top.SecurityTypes.Add(info.Metadata);
                tell = false;
            }
            List<Exception>? failures = null;
            RaiseBulkExecuted(info, operation, affected, ref failures);
            if (tell)
                TellSecurityChanged(info.Metadata, ref failures);
            if (failures is not null)
                throw new SpoAfterCommitException(failures, SpoCommitResult.Empty);
            return affected;
        }
        // D-92: a refused set statement and one that ran out of its lock wait are recorded as a refused save is; its transaction is over here,
        // and inside a block the entry waits for the block's end.
        catch (SpoAccessDeniedException denied) when (model.AuditTable is not null)
        {
            await RecordDeniedAsync(async, denied).ConfigureAwait(false);
            throw;
        }
        catch (Exception failure) when (model.AuditTable is not null && IsLockTimeout(failure))
        {
            await RecordSecurityAuditAsync(async, Abstractions.Audit.SpoAuditKind.LockTimeout, InfoFor(entityType).Metadata, null, SpoLockTimeoutException.ErrorCode).ConfigureAwait(false);
            throw;
        }
        finally
        {
            Leave(nested);
        }
    }

    // What a set of rows cannot be checked for is refused before any SQL (D-137).
    // Card P1.F2b.10: the statement on a class of a hierarchy changes the rows of the classes below it too, so each of them is checked.
    private void RefuseBulk(EntityInfo info, bool delete, bool purge, bool withoutHooks)
    {
        RefuseRestrictedFileRead(info);
        var name = info.Metadata.ClrName;
        var classes = model.ClassesOf(info);
        if (!withoutHooks && classes.Any(c => (c.Metadata.Hooks & (delete ? RemoveHooks : SaveHooks)) != 0))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(name, "hooks"));
        // A gate that cannot answer for a set refuses the call; one that can is asked in AskBulkGates.
        if ((IsSystem ? model.SystemWriteGates : model.WriteGates).Any(static g => g is not ISpoBulkWriteGate))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(name, "write gate"));
        // Card P1.F5d.4: a set statement would leave the content of the files it removes behind (in database tables or external stores).
        if (delete && model.FileStorage?.Stores is not null && classes.Any(static c => Files.FileOwnership.IsFile(c.Metadata.Hierarchy?.RootId ?? c.Metadata.Id)))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(name, "file content"));
        if (delete && classes.Any(static c => c.HasAggregated))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(name, "owned objects"));
        // D-135: a set statement does not raise a legacy lock counter yet (card P1.F22.1); a counter NULL would stay NULL. A hard delete raises none.
        if ((!delete || (info.HasSoftDelete && !purge)) && classes.Any(static c => c.HasLockCounter))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(name, "legacy lock counter"));
        // A set statement could make the condition of a number true for rows that then have no number.
        if (!delete && classes.Any(static c => c.Sequentials.Any(static s => s.Property.Sequential?.AssignWhen is not null)))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(name, "conditional number"));
    }

    // What a commit protects, a set statement does not set (#557), for a system ObjectSpace and without hooks too: these keep the data
    // whole, they are no rule of the context. The targets are those of the class, the series those of it and every class below it.
    private void RefuseProtectedSets(EntityInfo info, List<BulkAssignment> sets)
    {
        var classes = model.ClassesOf(info);
        var isFile = Files.FileOwnership.IsFile(info.Metadata.Hierarchy?.RootId ?? info.Metadata.Id);
        HashSet<string>? subjectLinks = null;
        foreach (var assignment in sets)
        {
            var column = 0;
            while (info.Table.Columns[column].Name != assignment.Column)
                column++;
            var property = info.PropertyAt(column);
            // A reference that owns its target (a file reference is one) would give it a second owner or leave it without one; the
            // reference of an attachment back to its owner would move the file, which has one owner for its whole life.
            if (property.ReferencedType is not null)
                foreach (var association in info.Metadata.Associations)
                {
                    if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers is not [var number] || number != property.Number)
                        continue;
                    if (Files.FileOwnership.IsFileReference(association) || (isFile && IsOwnedBack(association)))
                        throw Refused("file content");
                    if (association.IsAggregated)
                        throw Refused("owned objects");
                }
            // What FrankenSPO writes on a file row, and the media type, which a commit keeps within the type detected from the content
            // (the generic type is within every one).
            if (isFile && (IsFileSystemField(property.Number)
                || (property.Number == MimeTypeNumber && !(assignment.Value is BulkConstant { Value: string type } && Files.ContentSniffer.MayBeRenamed(type, null)))))
                throw Refused("file content");
            foreach (var one in classes)
                foreach (var sequential in one.Sequentials)
                    if (sequential.SeriesColumns.Any(c => one.Table.Columns[c].Name == assignment.Column))
                        throw Refused("numbered series");
            // Card P1.F16: an encrypted value is bound to its person; a commit writes it again when the person changes, a statement cannot.
            if ((model.HasProtectedFields || model.HasProtectedContent) && (subjectLinks ??= SubjectLinksOf(info)).Contains(assignment.Column))
                throw Refused("personal data");
            // As CheckRequiredInNullable does for a commit: the column takes NULL for the other classes, the property does not.
            // The constant null is the same mistake as into a NOT NULL column, so it is the same error.
            if (info.RequiredInNullable.Contains(column) && MayBeNull(info, assignment.Value))
            {
                var (table, name) = info.StoredName(column);
                throw assignment.Value is BulkConstant
                    ? new SpoNotNullViolationException(table: table, columns: [name], entity: info.Metadata.ClrName)
                    : SpoQueryNotSupportedException.ForNullableValue(name);
            }
        }

        SpoObjectSpaceException Refused(string reason) =>
            new(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, reason));
    }

    // A commit checks the declared length of a text (D-130) and SQLite enforces none, so a set statement gives a bounded column only what
    // fits by declaration, whatever the rows hold today. Constants were checked with their value (BulkTranslator.Constant).
    private static void RefuseTooLongSets(EntityInfo info, List<BulkAssignment> sets)
    {
        foreach (var assignment in sets)
        {
            var column = 0;
            while (info.Table.Columns[column].Name != assignment.Column)
                column++;
            if (info.Table.Columns[column] is { StorageType: SpoStorageType.String, MaxLength: { } max } && !FitsByDeclaration(info, assignment.Value, max))
            {
                var (table, name) = info.StoredName(column);
                throw SpoValueException.TextTooLong(table, name, max);
            }
        }
    }

    private static bool FitsByDeclaration(EntityInfo info, BulkValue value, int max) => value switch
    {
        BulkConstant => true,
        BulkColumn c => info.Table.Columns.Any(s => s.Name == c.Column && s.StorageType == SpoStorageType.String && s.MaxLength <= max),
        BulkCoalesce c => FitsByDeclaration(info, c.Left, max) && FitsByDeclaration(info, c.Right, max),
        _ => false, // arithmetic makes no text
    };

    private static bool IsFileSystemField(int number) =>
        FileSystemFields.Any(f => f.Number == number) || ImageSystemFields.Any(f => f.Number == number);

    private static bool MayBeNull(EntityInfo info, BulkValue value) => value switch
    {
        BulkConstant c => c.Value is null,
        BulkColumn c => Enumerable.Range(0, info.Table.Columns.Count)
            .Any(i => info.Table.Columns[i].Name == c.Column && info.Table.Columns[i].IsNullable && !info.RequiredInNullable.Contains(i)),
        BulkBinary b => MayBeNull(info, b.Left) || MayBeNull(info, b.Right),
        BulkCoalesce c => MayBeNull(info, c.Left) && MayBeNull(info, c.Right),
        _ => true,
    };

    // The reference columns of the class that lie on a path from personal data to its data subject, its own or that of a class that
    // refers to it (the content of an encrypted file property too).
    private HashSet<string> SubjectLinksOf(EntityInfo info)
    {
        var links = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in model.Entities)
        {
            if (model.FindEntity(entity.ClrName) is not { } holder)
                continue;
            foreach (var column in holder.Protected)
                if (column.Protection is { IsPersonalData: true, Retain: false })
                    Walk(holder, column.SubjectPath);
            foreach (var file in holder.ProtectedFiles?.Values ?? [])
                if (file.Protection is { IsPersonalData: true, Retain: false })
                    Walk(holder, file.SubjectPath);
        }
        return links;

        void Walk(EntityInfo at, IReadOnlyList<int>? path)
        {
            foreach (var number in path ?? [])
            {
                var column = at.FindColumnByNumber(number);
                if (column < 0)
                    return;
                if (at.Identity == info.Identity)
                    links.Add(at.Table.Columns[column].Name);
                var association = at.Metadata.Associations.FirstOrDefault(a => a.Kind == AssociationKind.Reference
                    && a.ForeignKeyFieldNumbers is [var key] && key == number);
                if (association is null || model.FindEntity(association.TargetClrType) is not { } target)
                    return;
                at = target;
            }
        }
    }

    // Every registered bulk gate is asked; the first denial is the access error, the extra filters are ANDed behind the statement's filter.
    private SpoPredicate? AskBulkGates(EntityInfo info, SpoWriteOperation operation, List<BulkAssignment>? sets, SpoPredicate? where)
    {
        var gates = IsSystem ? model.SystemWriteGates : model.WriteGates;
        if (gates.Count == 0)
            return where;
        var fields = sets is null ? [] : sets.Select(a => info.PropertyAt(info.Table.Columns.ToList().FindIndex(c => c.Name == a.Column)).ClrName).ToList();
        var change = new SpoBulkChange(info.Metadata, operation, fields, sets is null || sets.All(static a => a.Value is BulkConstant));
        var outer = BeginUserCode(UserCode.Server, "ISpoBulkWriteGate.CheckBulk");
        try
        {
            foreach (var gate in gates.OfType<ISpoBulkWriteGate>())
            {
                var answer = gate is ISpoSpaceBulkWriteGate withSpace ? withSpace.CheckBulk(change, Context, this) : gate.CheckBulk(change, Context);
                if (!answer.IsAllowed)
                    throw new SpoAccessDeniedException(info.Metadata.ClrName, operation, answer.ReasonCode!); // Safe: a denial always has a reason code
                if (answer.ExtraFilter is { } extra)
                {
                    var predicate = FilterRenderer.Render(extra, info, Context, (connection as ISqlDialectProvider)?.Dialect, model.Provider.Name);
                    where = where is null ? predicate : new SpoAndPredicate(where, predicate);
                }
            }
        }
        finally
        {
            EndUserCode(outer);
        }
        return where;
    }

    // Field access (card P1.F10.9): every target passes the write check; every field the statement reads passes the read check, in the
    // filter and in the right side of a set expression, so a bulk update never copies a field the context may not read into one it may.
    private void CheckBulkFields(EntityInfo info, List<BulkAssignment>? sets, SpoPredicate? where)
    {
        var grants = rowScope.Grants;
        if (grants is null)
            return;
        if (sets is not null)
        {
            foreach (var assignment in sets)
            {
                // The statement writes the rows of the classes below too, so each of them must grant the field.
                if (!grants.MayWrite(info, assignment.Column))
                    throw new SpoAccessDeniedException(info.Metadata.ClrName, SpoWriteOperation.Update, SpoAccessDeniedException.FieldNotGranted);
            }
        }
        // A hierarchy class's view is no table the grants know, so its filter is checked against the class itself (card P1.F2b.10).
        if (info.Levels is null)
            grants.Refuse(new SpoQuery(info.Table, where, [], null, null));
        else
            grants.Refuse(info, where);
        if (sets is not null)
            foreach (var read in sets.SelectMany(a => BulkTranslator.ColumnsRead(a.Value)))
                grants.Refuse(info, read);
    }

    // A commit checks the update restriction on the new values too, so a row never moves out of the context's reach (card P1.F14.7); a set
    // statement cannot check each row's new values, so it may not set a column the restriction names. Any node the walk does not know
    // counts as naming every column.
    private void RefuseRowRuleSets(EntityInfo info, List<BulkAssignment>? sets)
    {
        if (sets is null || IsSystem || rowScope.Seam is not { } seam)
            return;
        var restriction = info.Levels is null ? seam.For(info.Table, SpoOperation.Update) : seam.For(info, SpoOperation.Update);
        if (restriction is null)
            return;
        var targets = sets.Select(static a => a.Column).ToHashSet(StringComparer.Ordinal);
        if (RuleNames(restriction, targets))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRefused, CoreMessages.ObjectSpaceBulkRefused(info.Metadata.ClrName, "row rule"));
    }

    private static bool RuleNames(SpoPredicate? predicate, HashSet<string> columns) => predicate switch
    {
        null or SpoConstantPredicate => false,
        SpoComparisonPredicate c => columns.Contains(c.Column),
        SpoColumnComparisonPredicate c => columns.Contains(c.Column) || columns.Contains(c.OtherColumn),
        SpoStringMatchPredicate s => columns.Contains(s.Column),
        SpoNullCheckPredicate n => columns.Contains(n.Column),
        SpoKeyInPredicate k => k.Columns.Any(columns.Contains),
        SpoRowComparisonPredicate r => r.Columns.Any(columns.Contains),
        SpoCompanyScopePredicate c => columns.Contains(c.Column),
        SpoScopePredicate s => columns.Contains(s.Column),
        SpoTypePredicate t => columns.Contains(t.Column),
        SpoSubqueryPredicate s => columns.Contains(s.Column),
        SpoNotPredicate not => RuleNames(not.Operand, columns),
        SpoAndPredicate and => RuleNames(and.Left, columns) || RuleNames(and.Right, columns),
        SpoOrPredicate or => RuleNames(or.Left, columns) || RuleNames(or.Right, columns),
        SpoExpressionComparisonPredicate e => RuleNames(e.Left, columns) || RuleNames(e.Right, columns),
        SpoExpressionNullCheckPredicate e => RuleNames(e.Expression, columns),
        _ => true,
    };

    private static bool RuleNames(SpoValueExpression? expression, HashSet<string> columns) => expression switch
    {
        null or SpoConstantValueExpression => false,
        SpoColumnValueExpression c => columns.Contains(c.Column),
        SpoNegateValueExpression n => RuleNames(n.Operand, columns),
        SpoFunctionValueExpression f => RuleNames(f.Operand, columns),
        SpoArithmeticValueExpression a => RuleNames(a.Left, columns) || RuleNames(a.Right, columns),
        SpoCoalesceValueExpression c => RuleNames(c.Left, columns) || RuleNames(c.Right, columns),
        SpoConditionalValueExpression c => RuleNames(c.Condition, columns) || RuleNames(c.WhenTrue, columns) || RuleNames(c.WhenFalse, columns),
        _ => true,
    };

    // A reference the call sets must point to a row the context can read: one count per target through the read pipeline (tenant,
    // companies, query filters), without the target's global filters, which do not restrict writes (D-128).
    private async Task CheckBulkReferencesAsync(bool async, EntityInfo info, List<(EntityInfo Target, object Key)> references, CancellationToken ct)
    {
        foreach (var (target, key) in references)
        {
            var column = target.Table.Columns[target.KeyColumns[0]].Name;
            var query = new SpoQuery(target.Table, new SpoKeyInPredicate([column], [[key]]), [], null, null);
            var scope = target.GlobalFilters.Count == 0 ? rowScope : rowScope.Ignoring(target, target.GlobalFilters.Select(static g => g.Name));
            Checkpoint(ct); // a statement boundary (D-81)
            TraceAs(SpoTraceOperation.Query, target);
            var visible = async ? await connection.CountAsync(scope.Query(query), ct) : connection.Count(scope.Query(query));
            if (visible == 0)
                throw new SpoAccessDeniedException(info.Metadata.ClrName, SpoWriteOperation.Update, SpoAccessDeniedException.ReferenceNotReadable);
        }
    }

    private BulkCommand BuildBulk(EntityInfo info, SpoPredicate? where, List<BulkAssignment>? sets, bool purge)
    {
        var operation = sets is null ? SpoOperation.Delete : SpoOperation.Update;
        var scope = rowScope;
        // The scope first (tenant, companies), then the filter of the query, the read restrictions (query filters, global filters) and
        // the restriction of the operation: a row the context could not read or may not write is not in the statement.
        // Card P1.F2b.10: a class of a hierarchy is filtered on its read table (its root's, or the joined read) behind its type condition,
        // and the restriction of the operation is the class's own.
        var hierarchy = info.Levels is not null;
        var exactWrite = purge ? SpoWriteOperation.Purge : (SpoWriteOperation?)null;
        var restriction = IsSystem ? null : hierarchy
            ? scope.Seam?.For(info, operation, exactWrite: exactWrite)
            : scope.Seam?.For(info.Table, operation, exactWrite: exactWrite);
        var filtered = restriction is null ? where : where is null ? restriction : new SpoAndPredicate(where, restriction);
        // Card P1.F18.25: a set statement's later statements may change what a subtype probe reads (HierarchyBulk orders by the columns its
        // filter names, which a probe hides): refused, never a statement whose rows depend on that order.
        if (SubtypeConditions.Contains(filtered))
            throw SpoQueryNotSupportedException.ForOperator(SubtypeConditions.NameOf(filtered) ?? "is");
        var table = info.Table;
        if (hierarchy)
        {
            table = info.Table.ReadAs!; // Safe: every class with levels reads through its root's table or a read shape.
            if (info.Table.TypeFilter is { } type)
                filtered = filtered is null ? type : new SpoAndPredicate(type, filtered);
        }
        var stored = table.StoredTable ?? table; // a read shape in tenant or company mode is a view too (card P1.F2b.10)
        var scoped = scope.Where(info.Table, filtered); // the class's view: its read filters, not its root's (card P1.F2b.10)

        var now = model.UtcNow();
        // D-183 (2), card P1.F5b.9: a statement that sets only [SpoNotVersioned] properties raises no version, as a commit raises none. Asked
        // before the stamps join the list; the list is the application's own set here.
        var versioned = sets is null || !sets.All(a => IsNotVersionedColumn(info, a.Column));
        var assignments = sets ?? [];
        var delete = sets is null;
        var removal = delete && info.HasSoftDelete && !purge;
        if (delete && !removal)
        {
            // A hard delete: the link rows of the rows it deletes go first, in the same transaction, selected by the same filter.
            var before = new List<(SchemaTable Table, SpoPredicate Where)>();
            var key = info.Table.Columns[info.KeyColumns[0]].Name; // the Id, not the tenant column that leads a stored key
            foreach (var link in model.Links)
            {
                var ends = new List<string>(2);
                if (LinkEnd(info, link.First))
                    ends.Add(link.FirstColumn);
                if (LinkEnd(info, link.Second))
                    ends.Add(link.SecondColumn);
                foreach (var end in ends)
                {
                    var inner = new SpoSubqueryPredicate(end, stored, key, scoped);
                    before.Add((link.Table, scope.Where(link.Table, inner, filtered: false)!));
                }
            }
            return hierarchy ? HierarchyBulk.Build(info, scoped, null, before, model.EntityOfTable, LevelScope) : new BulkCommand(stored, scoped, null, before);
        }

        if (removal || !delete)
        {
            if (removal)
            {
                // D-135: a legacy marker takes a value of its own for each bulk delete, as a commit does.
                assignments = [new BulkAssignment(info.Table.Columns[info.IsDeletedColumn].Name, info.HasDeleteMarker ? new BulkConstant(NewMarker()) : new BulkConstant(true))];
                if (info.DeletedAtColumn >= 0)
                    assignments.Add(new BulkAssignment(info.Table.Columns[info.DeletedAtColumn].Name, new BulkConstant(now)));
                if (info.DeletedByColumn >= 0)
                    assignments.Add(new BulkAssignment(info.Table.Columns[info.DeletedByColumn].Name, ByValue(info, info.DeletedByColumn)));
                if (info.DeletedByIdColumn >= 0)
                    assignments.Add(new BulkAssignment(info.Table.Columns[info.DeletedByIdColumn].Name, ActorIdValue(info, info.DeletedByIdColumn)));
            }
            if (info.HasVersion && versioned)
                assignments.Add(new BulkAssignment(info.Table.Columns[info.VersionColumn].Name,
                    new BulkBinary('+', new BulkColumn(info.Table.Columns[info.VersionColumn].Name), new BulkConstant(1L))));
            if (info.HasAuditTimes)
                assignments.Add(new BulkAssignment(info.Table.Columns[info.ModifiedColumn].Name, new BulkConstant(now)));
            if (info.ModifiedByColumn >= 0)
                assignments.Add(new BulkAssignment(info.Table.Columns[info.ModifiedByColumn].Name, ByValue(info, info.ModifiedByColumn)));
            if (info.ModifiedByIdColumn >= 0)
                assignments.Add(new BulkAssignment(info.Table.Columns[info.ModifiedByIdColumn].Name, ActorIdValue(info, info.ModifiedByIdColumn)));
        }
        return hierarchy ? HierarchyBulk.Build(info, scoped, assignments, [], model.EntityOfTable, LevelScope) : new BulkCommand(stored, scoped, assignments, []);
    }

    private static bool IsNotVersionedColumn(EntityInfo info, string name)
    {
        for (var column = 0; column < info.Table.Columns.Count; column++)
            if (info.Table.Columns[column].Name == name)
                return info.ColumnProperties[column] is { IsNotVersioned: true };
        return false;
    }

    // The row scope of a bulk statement on one table of a hierarchy class (card P1.F2b.10): the tenant and the companies, not the read filters,
    // which the key selection over the class's joined read carries.
    private SpoPredicate LevelScope(SchemaTable table, SpoPredicate where) => rowScope.Where(table, where, filtered: false)!; // Safe: where is not null

    // The link rows a hard delete of the class's rows must remove: those of its own associations and, for a class of a hierarchy, those of
    // every class of the hierarchy (an ancestor's association holds the class's rows, a descendant's those of its rows of that class).
    private bool LinkEnd(EntityInfo info, EntityMetadata end) =>
        ReferenceEquals(end, info.Metadata)
        || (info.Levels is not null && model.ClassOfType(end.Id.Value) is { } other && string.Equals(other.Identity, info.Identity, StringComparison.Ordinal));

    // The "by" stamp: the context's user, at most 250 characters, or NULL without one.
    private BulkConstant ByValue(EntityInfo info, int column)
    {
        var user = Context.UserId;
        if (user is { Length: > EntityInfo.MaxByLength })
            throw Data.SpoValueException.TextTooLong(info.Table.Name, info.Table.Columns[column].Name, EntityInfo.MaxByLength).For(info.Metadata.ClrName);
        return new BulkConstant(user);
    }

    private Task<int> RunBulkAsync(bool async, IBulkConnection bulk, EntityInfo info, BulkCommand command, BulkAuditPlan? audit,
        (List<string> Names, int Key, int Version, int Company, int Owner)? auditColumns, int decidedOn, Func<Task> checkStored, CancellationToken ct) =>
        RunWriteAsync(async, async transaction =>
        {
            if (decidedOn != securityAnswersForgotten)
                throw new RulesChangedException();
            await checkStored();
            var outcome = new BulkOutcome(0, []);
            int affected;
            try
            {
                if (audit is not null)
                {
                    // The keys come back with the statement; more than the limit are counted and dropped.
                    outcome = async
                        ? await bulk.ExecuteBulkReturningAsync(transaction, command, model.BulkAuditRowLimit, ct)
                        : bulk.ExecuteBulkReturning(transaction, command, model.BulkAuditRowLimit);
                    affected = outcome.Affected;
                }
                else
                    affected = async ? await bulk.ExecuteBulkAsync(transaction, command, ct) : bulk.ExecuteBulk(transaction, command);
            }
            catch (Exception ex) when (NoteClass(ex, info))
            {
                throw;
            }
            catch (Exception ex) when (MapViolation(ex, info) is { } violation)
            {
                throw violation;
            }
            // Too many rows: the statement is undone with its transaction or savepoint, and the error says how many matched (card P1.F22.3).
            if (affected > model.BulkAuditRowLimit)
                throw new SpoObjectSpaceException(SpoObjectSpaceException.BulkRowLimit,
                    CoreMessages.ObjectSpaceBulkRowLimit(info.Metadata.ClrName, affected, model.BulkAuditRowLimit));
            // The entries go into the statement's own transaction: a failure here undoes the statement too.
            if (audit is not null)
                await WriteBulkAuditAsync(async, transaction, info, audit, auditColumns!.Value, outcome, ct); // Safe: set together with audit
            return affected;
        }, ct, uncertainWriteTypes: [info.Metadata]);

    // The security re-check alone, in a transaction (or savepoint) that writes nothing.
    private async Task<bool> RightsChangedAsync(bool async, int decidedOn, CancellationToken ct)
    {
        await RunWriteAsync(async, static _ => Task.FromResult(0), ct);
        return decidedOn != securityAnswersForgotten;
    }

    // The re-check found newer rules than the ones a set statement was built with. Never leaves ExecuteBulkAsync.
    private sealed class RulesChangedException : Exception;

    // Runs one write at once: in its own transaction, or behind a savepoint of the open block so a failure undoes it alone and the block
    // stays usable (D-86).
    private async Task<int> RunWriteAsync(bool async, Func<ISpoTransaction, Task<int>> work, CancellationToken ct,
        IReadOnlyList<EntityMetadata>? uncertainWriteTypes = null)
    {
        var running = block;
        var uncertain = false;
        ISpoTransaction transaction;
        var savepoint = default(SpoSavepoint);
        if (running is null)
            transaction = await BeginOwnAsync(async, new SpoTransactionStart(model.LockWait), ct);
        else
        {
            transaction = running.Transaction;
            savepoint = await OpenSavepointAsync(async, running, ct);
        }

        var kept = false;
        try
        {
            // Card P1.F14.5: as in a commit, the context is checked against the stored user and rules inside the transaction that writes.
            if (GuardedContext is { } guard)
                await RecheckContextAsync(guard, async, ct);
            var affected = await work(transaction);
            if (running is not null)
            {
                await ReleaseSavepointAsync(async, running, savepoint);
                kept = true;
            }
            else
            {
                try
                {
                    if (async)
                        await transaction.CommitAsync(CancellationToken.None);
                    else
                        transaction.Commit();
                }
                catch (Exception failure) when (uncertainWriteTypes is not null
                    && opened is not IApplicationTransactionConnection { InApplicationTransaction: true }
                    && KnownCommitFailure(failure, checkBeforeSend: true) is null)
                {
                    uncertain = true;
                    throw new SpoCommitUncertainException([], SpoCommitResult.Empty, failure);
                }
            }
            return affected;
        }
        catch (Exception failure) when (running is not null && !kept)
        {
            await UndoSavepointAsync(async, running, savepoint, failure);
            throw;
        }
        finally
        {
            if (running is null)
            {
                try
                {
                    if (async) await transaction.DisposeAsync();
                    else transaction.Dispose();
                }
                catch when (uncertain)
                {
                    // Cleanup must not hide the COMMIT error or keep the failed connection alive.
                }
                if (uncertain && opened is { } failed)
                {
                    if (rare is not { LinkedConnectionBorrowers: > 0 } && !HasBorrowingChild(failed))
                        await GiveBackAsync(async, failed, useModelSource: true);
                    discarded = opened is not null;
                    if (model.SecurityChangeSinks.Count > 0 && uncertainWriteTypes is not null)
                    {
                        var changed = uncertainWriteTypes.Where(static type => type.SecurityRelevant).DistinctBy(static type => type.Id).ToArray();
                        if (changed.Length > 0)
                        {
                            List<Exception>? ignored = null;
                            TellSecurityChanged(changed, ref ignored);
                        }
                    }
                }
            }
        }
    }

    // Observe only: every handler runs, failures join one SPO1087 (D-124).
    private void RaiseBulkExecuted(EntityInfo info, SpoWriteOperation operation, int rows, ref List<Exception>? failures)
    {
        if (BulkExecuted is not { } handlers)
            return;
        RaiseAfterCommit(handlers, new SpoBulkExecutedEventArgs(info.Metadata, operation, rows), "BulkExecuted", ref failures);
    }

    // The sinks hear of a change of a marked class as of a commit (card P1.F10.10), after the statement stands; the failures of all sinks
    // are thrown together.
    private void TellSecurityChanged(IReadOnlyList<EntityMetadata> types)
    {
        List<Exception>? failures = null;
        TellSecurityChanged(types, ref failures);
        if (failures is not null)
            throw new SpoAfterCommitException(failures, SpoCommitResult.Empty);
    }

    private void TellSecurityChanged(EntityMetadata type, ref List<Exception>? failures) => TellSecurityChanged([type], ref failures);

    private void TellSecurityChanged(IReadOnlyList<EntityMetadata> types, ref List<Exception>? failures)
    {
        var outer = BeginUserCode(UserCode.AfterCommit, "ISpoSecurityChangeSink.SecurityDataChanged");
        try
        {
            foreach (var sink in model.SecurityChangeSinks)
                try
                {
                    sink.SecurityDataChanged(Context.TenantId, types);
                }
#pragma warning disable CA1031 // every sink runs whatever an earlier one threw; all failures are rethrown together (D-124)
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    (failures ??= []).Add(ex);
                }
        }
        finally
        {
            EndUserCode(outer);
        }
    }

    private async ValueTask CheckBulkProcessingRestrictionsAsync(bool async, EntityInfo info, SpoWriteOperation operation,
        BulkCommand command, bool useCache, CancellationToken ct)
    {
        if (model.SubjectStateTable is null || (IsSystem && CurrentRestrictionOverrideReason is not null))
            return;

        // The cached answer can refuse early. The write transaction reads stored state again before any affected row or link changes.
        IReadOnlyList<SubjectStateRow> restricted = useCache
            ? (await model.SubjectStateCache.GetAsync(async, model, connection, KeyTenant, ct)).Restricted
            : await SubjectStateStore.ReadTenantStatesAsync(async, model, connection, KeyTenant, SubjectStateKind.Restricted, ct);
        if (restricted.Count == 0)
            return;

        CheckBulkRestrictions(info, operation, restricted);
        // The link questions are statements of their own, so they run once: in the transaction, where the answer decides.
        if (!useCache)
            await CheckBulkLinkRestrictionsAsync(async, info, operation, command, restricted, ct);
    }

    // A bulk statement does not load rows. When a restricted person owns rows of this entity type, refuse the statement.
    private void CheckBulkRestrictions(EntityInfo info, SpoWriteOperation operation, IReadOnlyList<SubjectStateRow> restricted)
    {
        var holderRootId = RootOf(info.Metadata).Value;
        var seenRoots = new HashSet<Guid>();
        foreach (var row in restricted)
        {
            if (!seenRoots.Add(row.EntityId))
                continue;
            var matches = row.EntityId == holderRootId;
            if (!matches)
            {
                foreach (var entry in model.SubjectPaths.MembershipOf(new EntityId(row.EntityId)))
                {
                    if (RootOf(entry.Holder.Metadata).Value == holderRootId)
                    {
                        matches = true;
                        break;
                    }
                }
            }
            if (!matches && Files.FileOwnership.IsFile(new EntityId(holderRootId)))
            {
                foreach (var fileOwner in model.SubjectPaths.FileOwnersOf(new EntityId(row.EntityId)))
                {
                    if (fileOwner.FileRootId.Value == holderRootId)
                    {
                        matches = true;
                        break;
                    }
                }
            }
            if (matches)
            {
                var subjectName = model.FindEntity(row.EntityId)?.Metadata.ClrName ?? row.EntityId.ToString("D");
                throw new SpoSubjectRestrictedException(info.Metadata.ClrName, operation, subjectName);
            }
        }
    }
}
