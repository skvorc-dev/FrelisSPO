using System.Globalization;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// The audit of a bulk call (card P1.F22.3, D-92, D-118 (4)): the statement returns the keys of the rows it changed, and one entry per row is
// written in the same transaction, flagged as bulk. What cannot be audited per row is refused with SPO1383 before any SQL runs.
internal sealed partial class SpoObjectSpace
{
    // What a bulk call writes for each row it changes, decided before the statement runs.
    private sealed record BulkAuditPlan(SpoChangeOperation Operation, SpoAuditKind Kind, IReadOnlyList<AuditValueRecord>? Values, bool ReturnVersion, (EntityInfo Owner, int Column)? AggregatedOwner);

    // The plan of an audited class, or null for a class at level Basic (the stamps are its audit). Throws SPO1383 for what cannot be audited per row:
    // a class with classes below it (a row's class would not be known), and a hard delete that also removes the link rows of an association with an audited end
    // (the removals would go unrecorded).
    private BulkAuditPlan? PlanBulkAudit(EntityInfo info, bool purge, List<BulkAssignment>? sets, IReadOnlyList<(LambdaExpression Property, LambdaExpression? Expression, object? Value)>? entries)
    {
        var classes = model.ClassesOf(info);
        if (classes.Count > 1)
            UnauditedWriteGuard.Refuse(model, classes);
        var level = model.ResolveAuditLevel(info.Metadata);
        var delete = sets is null;
        var removal = delete && info.HasSoftDelete && !purge;
        // Checked for every class, also one at level Basic: the link rows belong to the association, so an audited other end needs its entry too.
        if (delete && !removal)
        {
            foreach (var link in model.Links)
            {
                if (!LinkEnd(info, link.First) && !LinkEnd(info, link.Second))
                    continue;
                // The refusal names the audited ends, which may be the other class only.
                var audited = new[] { link.First, link.Second }.Where(end => model.ResolveAuditLevel(end) >= SpoAuditLevel.Changes)
                    .Select(end => model.FindEntity(end.Id.Value)).OfType<EntityInfo>().Append(info).ToList();
                UnauditedWriteGuard.Refuse(model, audited);
            }
        }
        if (level < SpoAuditLevel.Changes)
            return null;

        var operation = !delete ? SpoChangeOperation.Updated : purge ? SpoChangeOperation.Purged : SpoChangeOperation.Deleted;
        // The same test BuildBulk makes: a statement that sets only [SpoNotVersioned] properties raises no version.
        var versioned = info.HasVersion && (delete ? removal : !sets!.All(a => IsNotVersionedColumn(info, a.Column)));
        var kind = !delete ? SpoAuditKind.BulkUpdate : purge ? SpoAuditKind.BulkPurge : SpoAuditKind.BulkDelete;
        return new BulkAuditPlan(operation, kind, level >= SpoAuditLevel.Values && !delete ? BulkAuditValues(info, sets!, entries!) : null, versioned, FindAggregatedOwner(info));
    }

    // A bulk change records the new value of a field set to a constant, with the old value marked as not recorded (the statement loads no row). A
    // field set from an expression, and any field that is not plain text (masked, hashed, excluded), is recorded as changed without a value.
    private static List<AuditValueRecord> BulkAuditValues(EntityInfo info, List<BulkAssignment> sets, IReadOnlyList<(LambdaExpression Property, LambdaExpression? Expression, object? Value)> entries)
    {
        var records = new List<AuditValueRecord>(sets.Count);
        for (var i = 0; i < sets.Count; i++)
        {
            var column = info.Table.Columns.ToList().FindIndex(c => c.Name == sets[i].Column);
            var property = info.PropertyAt(column);
            var treatment = AuditResolution.ResolveTreatment(property);
            if (treatment != SpoAuditTreatment.Plain || entries[i].Expression is not null)
            {
                records.Add(new AuditValueRecord(property.Number, property.ClrName, SpoAuditTreatment.Exclude, null, null, null, null, null));
                continue;
            }
            // A reference is set to an object: its key is the value.
            var raw = entries[i].Value is SPOLiteObject target ? target.SpoKeyObject : entries[i].Value;
            records.Add(new AuditValueRecord(property.Number, property.ClrName, SpoAuditTreatment.Plain, null, AuditValueFormatter.FormatPlain(raw, property), AuditEntryBuilder.OldNotRecorded, null, null));
        }
        records.Sort(static (a, b) => a.FieldNumber.CompareTo(b.FieldNumber));
        return records;
    }

    // The columns the main statement returns: the key, then (when they exist) the new version, the row's company and the owner of an aggregated child.
    private static (List<string> Names, int Key, int Version, int Company, int Owner) BulkAuditColumns(EntityInfo info, BulkCommand command, BulkAuditPlan plan, bool companyMode)
    {
        var names = new List<string>(info.Table.PrimaryKey);
        var key = names.Count;
        int Add(string? name)
        {
            if (name is null || !command.Table.Columns.Any(c => string.Equals(c.Name, name, StringComparison.Ordinal)))
                return -1;
            names.Add(name);
            return names.Count - 1;
        }
        var version = plan.ReturnVersion ? Add(info.Table.Columns[info.VersionColumn].Name) : -1;
        var company = companyMode ? Add(command.Table.CompanyColumn) : -1;
        var owner = plan.AggregatedOwner is { } aggregated ? Add(info.Table.Columns[aggregated.Column].Name) : -1;
        return (names, key, version, company, owner);
    }

    // The aggregated owner of a child class (card P1.F15.6): the association that points to it, and the column of its foreign key.
    private (EntityInfo Owner, int Column)? FindAggregatedOwner(EntityInfo childInfo)
    {
        var associations = childInfo.Metadata.Associations;
        for (var i = 0; i < associations.Count; i++)
        {
            var assoc = associations[i];
            if (assoc.Kind != AssociationKind.Reference || assoc.ForeignKeyFieldNumbers.Count != 1)
                continue;
            var ownerInfo = model.FindEntity(assoc.TargetClrType);
            if (ownerInfo is null)
                continue;
            var ownerAssocs = ownerInfo.Metadata.Associations;
            var owned = false;
            for (var j = 0; j < ownerAssocs.Count && !owned; j++)
                owned = ownerAssocs[j].IsAggregated && string.Equals(ownerAssocs[j].AssociationName, assoc.AssociationName, StringComparison.Ordinal);
            if (!owned)
                continue;
            var column = childInfo.FindColumnByNumber(assoc.ForeignKeyFieldNumbers[0]);
            if (column >= 0)
                return (ownerInfo, column);
        }
        return null;
    }

    // One entry per returned row, written with the statement's own transaction so both stand or fall together. The row limit was checked first.
    private async ValueTask WriteBulkAuditAsync(bool async, ISpoTransaction transaction, EntityInfo info, BulkAuditPlan plan,
        (List<string> Names, int Key, int Version, int Company, int Owner) columns, BulkOutcome outcome, CancellationToken ct)
    {
        if (outcome.Rows.Count == 0)
            return;
        var items = new List<AuditWriter.ChangeItem>(outcome.Rows.Count);
        foreach (var row in outcome.Rows)
        {
            long? version = columns.Version >= 0 && row[columns.Version] is { } v ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : null;
            // The returned row owns the audit entry. A missing company of an owned row must fail the statement's transaction.
            Guid? company = info.Table.CompanyColumn is not null
                ? (columns.Company >= 0 ? row[columns.Company] as Guid? : null)
                : context?.CurrentCompanyId;
            Guid? relatedId = null;
            string? relatedKey = null;
            if (columns.Owner >= 0 && plan.AggregatedOwner is { } owner && row[columns.Owner] is { } fk)
            {
                relatedId = owner.Owner.Metadata.Id.Value;
                relatedKey = fk is Guid g ? g.ToString("D") : Convert.ToString(fk, CultureInfo.InvariantCulture);
            }
            items.Add(new AuditWriter.ChangeItem(null, info, version, company, plan.Operation, plan.Values, relatedId, relatedKey, plan.Kind, null, AuditEntryBuilder.KeyTextOf(row, columns.Key)));
        }

        Guid? blockCorrelation = block is not null ? (block.AuditCorrelationId ??= SpoGuid.NewVersion7(model.TimeProvider)) : null;
        await AuditWriter.WriteChangesAsync(async, model, connection!, transaction, context, SystemReason, blockCorrelation, items, null, ct, null, AuditReason, AuditCorrelationId).ConfigureAwait(false);
    }
}
