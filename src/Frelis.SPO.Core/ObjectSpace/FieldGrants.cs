using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// The answers of the data layer's field accesses (D-88, card P1.F10.9) for one ObjectSpace: asked once per entity type, kept for the
/// ObjectSpace's life. Null for an ObjectSpace without a field access and for a system ObjectSpace.
/// </summary>
/// <remarks>
/// A field not granted for read is withheld: its column is rendered as <c>NULL</c> in every select list of the entity's rows, so the
/// positional row reads (a query, the read by key, the locked read, the reload) keep their column order and never see the value; the
/// object marks its slot, and the generated getter throws. A query whose filter, order, grouping, projection or aggregate names a
/// withheld column is refused before it runs (SPO1169). The key, the version and the system fields are always granted (SPO1170).
/// </remarks>
internal sealed class FieldGrants
{
    private readonly SpoModel model;
    private readonly ISpoExecutionContext context;
    private readonly IReadOnlyList<ISpoFieldAccess> accesses;
    private readonly ISpoObjectSpace? space;
    private readonly bool subjectExport;
    private readonly Dictionary<EntityInfo, Answer?> answers = [];
    private readonly Lock gate = new();

    private FieldGrants(SpoModel model, ISpoExecutionContext context, IReadOnlyList<ISpoFieldAccess> accesses, ISpoObjectSpace? space, bool subjectExport = false)
    {
        this.space = space;
        this.model = model;
        this.context = context;
        this.accesses = accesses;
        this.subjectExport = subjectExport;
    }

    /// <summary>The grants of an ObjectSpace; null when the data layer has no field access or the ObjectSpace is a system one.</summary>
    public static FieldGrants? For(SpoModel model, ISpoExecutionContext context, bool isSystem, ISpoObjectSpace? space = null) =>
        model.FieldAccess.Count == 0 || isSystem ? null : new(model, context, model.FieldAccess, space);

    /// <summary>The grants for a data-subject export (card P1.F17.3a): asks the data layer's field accesses with the system context, so fields denied for read are never selected.</summary>
    public static FieldGrants? ForExport(SpoModel model, ISpoExecutionContext context, ISpoObjectSpace? space = null) =>
        model.FieldAccess.Count == 0 ? null : new(model, context, model.FieldAccess, space, subjectExport: true);

    /// <summary>Forgets every answer, so the next statement asks the field accesses again (card P1.F14.6b, the commit re-check installed newer knowledge).</summary>
    public void Forget()
    {
        lock (gate)
        {
            answers.Clear();
            hierarchyWithheld.Clear();
        }
    }

    /// <summary>What one entity type may not read or write, by column; null when every field is granted.</summary>
    internal sealed class Answer(bool[] readDenied, bool[] writeDenied, IReadOnlyList<string> withheld)
    {
        private ulong[]? mask;
        private bool[]? deniedSlots;
        private string? signature;

        /// <summary>Per column of the view: not granted for read.</summary>
        public bool[] ReadDenied { get; } = readDenied;

        /// <summary>Per column of the view: not granted for write.</summary>
        public bool[] WriteDenied { get; } = writeDenied;

        /// <summary>The names of the columns not granted for read; empty when every read is granted.</summary>
        public IReadOnlyList<string> Withheld { get; } = withheld;

        public bool WithholdsReads => Withheld.Count > 0;

        /// <summary>The not-granted slots of an instance, as the bits <see cref="SPOLiteObject"/> keeps; shared by every object of the type.</summary>
        public ulong[]? Mask(EntityInfo info, SPOLiteObject entity)
        {
            if (!WithholdsReads)
                return null;
            if (mask is { } known)
                return known;
            var slots = info.Slots(entity);
            var bits = new ulong[(slots.Max() >> 6) + 1];
            for (var column = 0; column < ReadDenied.Length; column++)
                if (ReadDenied[column] && slots[column] is var slot and >= 0)
                    bits[slot >> 6] |= 1UL << (slot & 63);
            return mask = bits;
        }

        /// <summary>The not-granted columns as text, equal for two answers exactly when they deny the same columns; a part of a statement's shape key.</summary>
        public string Signature => signature ??= string.Create(ReadDenied.Length, ReadDenied, static (span, denied) =>
        {
            for (var column = 0; column < span.Length; column++)
                span[column] = denied[column] ? '1' : '0';
        });

        /// <summary>The slots the context may not read, by slot, for typed row access (card P1.F6.3b); the entity must have <see cref="EntityInfo.HasRowAccess"/>. Shared by every object of the type.</summary>
        public bool[] DeniedSlots(EntityInfo info)
        {
            if (deniedSlots is { } known)
                return known;
            var slots = new bool[info.SlotCount];
            for (var column = 0; column < ReadDenied.Length; column++)
                if (ReadDenied[column] && info.RowSlot(column) is var slot and >= 0)
                    slots[slot] = true;
            return deniedSlots = slots;
        }
    }

    /// <summary>The answer for <paramref name="info"/>, asked of every field access the first time; null when everything is granted.</summary>
    /// <exception cref="SpoObjectSpaceException">A field access denies a field the ORM needs (SPO1170).</exception>
    public Answer? Of(EntityInfo info)
    {
        lock (gate)
        {
            if (answers.TryGetValue(info, out var known))
                return known;
        }
        var answer = Ask(info);
        lock (gate)
            answers[info] = answer;
        return answer;
    }

    /// <summary>The withheld columns of the entity whose rows <paramref name="table"/> holds, or null.</summary>
    /// <remarks>
    /// Card P1.F2b.10: the view or the joined read of a class of a hierarchy withholds the columns any class its rows can be of withholds
    /// (the class and every class below it), never only the ones of the class that owns the root table.
    /// </remarks>
    public IReadOnlyList<string>? Withheld(SchemaTable table)
    {
        if (model.EntityOfTable(table) is not { } info)
            return null;
        if (info.Levels is null || !(ReferenceEquals(table, info.Table) || table.Shape is not null))
            return Of(info) is { WithholdsReads: true } answer ? answer.Withheld : null;
        return WithheldOfRows(info);
    }

    // What any class the rows of a statement on this class can be of withholds.
    private IReadOnlyList<string>? WithheldOfRows(EntityInfo info)
    {
        if (info.Levels is null)
            return Of(info) is { WithholdsReads: true } own ? own.Withheld : null;
        lock (gate)
        {
            if (hierarchyWithheld.TryGetValue(info, out var known))
                return known;
        }
        List<string>? all = null;
        foreach (var below in model.ClassesOf(info))
            if (Of(below) is { WithholdsReads: true } answer)
                foreach (var column in answer.Withheld)
                    if (!(all ??= []).Contains(column))
                        all.Add(column);
        lock (gate)
            hierarchyWithheld[info] = all;
        return all;
    }

    private readonly Dictionary<EntityInfo, IReadOnlyList<string>?> hierarchyWithheld = [];

    /// <summary>
    /// The names a condition may not use on the rows of <paramref name="table"/>: the withheld columns and the hidden hash columns of those
    /// that are searchable. An equality on a searchable field is a comparison of its hash, so the column's own name is not in the statement.
    /// </summary>
    private IReadOnlyList<string>? Unprobed(EntityInfo info, SchemaTable table) => WithHashes(info, Withheld(table));

    // Of a class by itself, for the statements whose table the grants do not know: the class and every class below it, whose rows it reaches too.
    private IReadOnlyList<string>? Unprobed(EntityInfo info) => WithHashes(info, WithheldOfRows(info));

    private static IReadOnlyList<string>? WithHashes(EntityInfo info, IReadOnlyList<string>? withheld)
    {
        if (withheld is null)
            return null;
        List<string>? all = null;
        foreach (var column in info.Protected)
            if (column.HashColumn is { } hash && withheld.Contains(info.Table.Columns[column.Column].Name))
                (all ??= [.. withheld]).Add(hash);
        return all ?? withheld;
    }

    /// <summary>
    /// Whether a set statement on <paramref name="info"/> may write the column: every class whose rows the statement reaches must grant it,
    /// the class and the ones below it.
    /// </summary>
    public bool MayWrite(EntityInfo info, string column)
    {
        foreach (var reached in model.ClassesOf(info))
            if (Of(reached) is { } answer)
                for (var i = 0; i < answer.WriteDenied.Length; i++)
                    if (answer.WriteDenied[i] && string.Equals(reached.Table.Columns[i].Name, column, StringComparison.Ordinal))
                        return false;
        return true;
    }

    /// <summary>Whether reads of <paramref name="info"/> withhold a column.</summary>
    public bool Withholds(EntityInfo info) => Of(info) is { WithholdsReads: true };

    private Answer? Ask(EntityInfo info)
    {
        if (info.IsView)
            return AskView(info);
        var properties = info.ColumnProperties;
        bool[]? read = null, write = null;
        var withheld = new List<string>();
        for (var column = 0; column < properties.Count; column++)
        {
            var property = properties[column];
            var readable = Granted(info, property, SpoOperation.Read);
            var writable = Granted(info, property, SpoOperation.Update);
            if (readable && writable)
                continue;
            // The key, the version and the system fields of the base classes (field numbers above 1000000) are what a save needs.
            var required = info.IsKeyColumn(column) || Schema.BaseFieldNumbers.IsSystem(property.Number) || (info.HasVersion && column == info.VersionColumn);
            // A snapshot export never materializes the owner object. It can withhold an owned file's content without withholding a field the ORM needs.
            var fileInExport = subjectExport && info.Metadata.Associations.Any(association =>
                association.ForeignKeyFieldNumbers is [var number] && number == property.Number && Files.FileOwnership.IsFileReference(association));
            // A complex value is made from all its members: it can be withheld as a whole, never in part.
            var partOfValue = !readable && info.ValueMemberOf(property.Number) is { } part && properties.Any(p =>
                info.ValueMemberOf(p.Number) is { } other && ReferenceEquals(other.Owner, part.Owner) && Granted(info, p, SpoOperation.Read));
            if (required || partOfValue || (!readable && !fileInExport && !model.GuardsReads(info, property)))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.FieldAccessRequired,
                    CoreMessages.FieldAccessRequired(info.Metadata.ClrName, property.ClrName)) { EntityName = info.Metadata.ClrName, PropertyName = property.ClrName };
            (read ??= new bool[properties.Count])[column] = !readable;
            (write ??= new bool[properties.Count])[column] = !writable;
            if (!readable)
                withheld.Add(info.Table.Columns[column].Name);
        }
        return read is null ? null : new Answer(read, write!, withheld); // Safe: read and write are set together
    }

    // Card P1.F19.4: a view property is granted only when the view itself and every source field it uses are granted for read.
    // A view marked [SpoViewUnrestricted] opts out of field rules.
    private Answer? AskView(EntityInfo info)
    {
        if (info.ViewUnrestrictedReason is not null)
            return null;
        var properties = info.ColumnProperties;
        var deps = info.ViewColumnDependencies;
        bool[]? read = null;
        var withheld = new List<string>();
        for (var column = 0; column < properties.Count; column++)
        {
            var property = properties[column];
            var readable = Granted(info, property, SpoOperation.Read);
            if (readable && deps is not null && column < deps.Count)
            {
                foreach (var (srcEntity, srcProp) in deps[column])
                {
                    if (!ReadableOnRows(srcEntity, srcProp))
                    {
                        readable = false;
                        break;
                    }
                }
            }
            if (readable)
                continue;
            (read ??= new bool[properties.Count])[column] = true;
            if (!info.IsKeyColumn(column))
                withheld.Add(info.Table.Columns[column].Name);
        }
        return read is null ? null : new Answer(read, new bool[properties.Count], withheld);
    }

    /// <summary>Refuses reading a view whose WHERE/HAVING or Id depends on a source field not granted to the context (card P1.F19.4, SPO1169).</summary>
    public void RefuseView(EntityInfo info)
    {
        if (!info.IsView || info.ViewUnrestrictedReason is not null)
            return;
        if (info.ViewFilterDependencies is { Count: > 0 } filterDeps)
        {
            foreach (var (srcEntity, srcProp) in filterDeps)
            {
                if (!ReadableOnRows(srcEntity, srcProp))
                    throw new SpoFieldNotGrantedException(srcEntity.Metadata.ClrName, srcProp.ClrName);
            }
        }
        if (Of(info) is { ReadDenied.Length: > 0 } answer && answer.ReadDenied[0])
            throw NotGranted(info, info.Table.Columns[0].Name);
    }

    // A view over a class of a hierarchy reads the rows of the classes below it too: each of them must grant the field.
    private bool ReadableOnRows(EntityInfo source, Abstractions.Metadata.PropertyMetadata property)
    {
        foreach (var reached in model.ClassesOf(source))
            if (reached.ColumnProperties.FirstOrDefault(p => p.Number == property.Number && string.Equals(p.ClrName, property.ClrName, StringComparison.Ordinal)) is { } own
                && !Granted(reached, own, SpoOperation.Read))
                return false;
        return true;
    }

    // A member of a complex value is a field of its own to the ORM, but an application restricts the property that holds the value: both are asked.
    private bool Granted(EntityInfo info, Abstractions.Metadata.PropertyMetadata property, SpoOperation operation) =>
        Asked(info, property, operation) && (info.ValueMemberOf(property.Number) is not { } member || Asked(info, member.Owner, operation));

    private bool Asked(EntityInfo info, Abstractions.Metadata.PropertyMetadata property, SpoOperation operation)
    {
        for (var i = 0; i < accesses.Count; i++)
            if ((accesses[i] is ISpoSpaceFieldAccess withSpace && space is not null
                    ? withSpace.Grant(info.Metadata, property, operation, Ready(space), space)
                    : accesses[i].Grant(info.Metadata, property, operation, context)) != SpoFieldGrant.Granted)
                return false;
        return true;
    }

    // Card P1.F14.6: as for the query-filter seam, a field access that reads what the ObjectSpace knows is asked after its first database call.
    private ISpoExecutionContext Ready(ISpoObjectSpace target)
    {
        (target as SpoObjectSpace)?.EnsureContextKnown();
        return context;
    }

    /// <summary>
    /// Refuses a query on <paramref name="table"/> that filters, sorts, groups or projects over a withheld column, before it runs: its
    /// value could be probed from the rows that match (SPO1169).
    /// </summary>
    public void Refuse(SpoQuery query)
    {
        // Seam for step F16 (card P1.F18.10): protected fields join the withheld columns here, so text and JSON filters, sorts, cursor keys and
        // totals are refused like LINQ; a searchable one will be let through for equality, inequality and sets only.
        if (model.EntityOfTable(query.Table) is { } info)
        {
            if (info.IsView)
                RefuseView(info);
            if (Unprobed(info, query.Table) is { } withheld && FirstNamed(query, withheld) is { } column)
                throw NotGranted(info, column);
        }
        foreach (var order in query.OrderBy)
            RefuseCollectionValue(order.Expression);
        foreach (var expression in query.SelectExpressions ?? [])
            RefuseCollectionValue(expression);

        // Card P1.F18.29: a join probes the value of both its columns (a row matches or not), each under its own side's grants.
        foreach (var join in Sql.SqlRenderer.Joins(query))
        {
            var outerTable = join.OuterAlias is null || string.Equals(join.OuterAlias, query.Alias, StringComparison.Ordinal)
                ? query.Table
                : Sql.SqlRenderer.Joins(query).First(j => string.Equals(j.Inner.Alias, join.OuterAlias, StringComparison.Ordinal)).Inner.Table;
            RefuseJoinColumn(outerTable, join.OuterColumn);
            RefuseJoinColumn(join.Inner.Table, join.InnerColumn);
        }
        // Card P1.F18.2: a column read through a reference path is a column of the path's target, under the target's own grants.
        foreach (var join in query.References ?? [])
        {
            var targetTable = join.HierarchyTarget ?? join.Table;
            if (model.EntityOfTable(targetTable) is not { } target || Unprobed(target, targetTable) is not { } targetWithheld)
                continue;
            var prefix = join.Path + ".";
            if (FirstNamed(query, [.. targetWithheld.Select(c => prefix + c)]) is { } path)
                throw NotGranted(target, path[prefix.Length..]);
        }
    }

    private void RefuseJoinColumn(Abstractions.Schema.SchemaTable table, string column)
    {
        if (model.EntityOfTable(table) is { } info && Unprobed(info, table) is { } withheld && withheld.Contains(column, StringComparer.Ordinal))
            throw NotGranted(info, column);
    }

    /// <summary>
    /// Refuses a filter whose condition over children names a column of the child that the context may not read, or the child's reference column
    /// that holds the owner's key (card P1.F18.11, SPO1169): the existence or the count of matching children would reveal it. Each node is
    /// checked against its own child's grants, never against the owner's: a column of the same name on both sides is not confused.
    /// </summary>
    public void RefuseCollections(SpoPredicate? where)
    {
        switch (where)
        {
            case SpoCollectionPredicate c:
                if (model.EntityOfTable(c.Child) is { } child && Unprobed(child, c.Child) is { } withheld)
                {
                    if (c.ChildColumn is { } link && withheld.Contains(link))
                        throw NotGranted(child, link);
                    if (c.AggregateColumn is { } aggregate && withheld.Contains(aggregate))
                        throw NotGranted(child, aggregate);
                    if ((NamesExpr(c.RegisteredAggregate, withheld) ?? Names(c.Condition, withheld)) is { } column)
                        throw NotGranted(child, column);
                }
                RefuseCollections(c.Condition);
                break;
            case SpoSubtypePredicate s:
                // Card P1.F18.25: the subtype's condition reads the subtype's columns, under the subtype's own grants (its view's answer).
                if (model.EntityOfTable(s.Target) is { } subtype)
                    Refuse(subtype, s.Condition);
                else
                    RefuseCollections(s.Condition);
                break;
            case SpoAndPredicate a:
                RefuseCollections(a.Left);
                RefuseCollections(a.Right);
                break;
            case SpoOrPredicate o:
                RefuseCollections(o.Left);
                RefuseCollections(o.Right);
                break;
            case SpoNotPredicate n:
                RefuseCollections(n.Operand);
                break;
            case SpoExpressionComparisonPredicate comparison:
                RefuseCollectionValue(comparison.Left);
                RefuseCollectionValue(comparison.Right);
                break;
            case SpoExpressionNullCheckPredicate check:
                RefuseCollectionValue(check.Expression);
                break;
        }
    }

    private void RefuseCollectionValue(SpoValueExpression? expression)
    {
        switch (expression)
        {
            case SpoCollectionValueExpression total:
                RefuseCollections(total.Binding);
                break;
            case SpoArithmeticValueExpression arithmetic:
                RefuseCollectionValue(arithmetic.Left);
                RefuseCollectionValue(arithmetic.Right);
                break;
            case SpoCoalesceValueExpression coalesce:
                RefuseCollectionValue(coalesce.Left);
                RefuseCollectionValue(coalesce.Right);
                break;
            case SpoNegateValueExpression negate:
                RefuseCollectionValue(negate.Operand);
                break;
            case SpoFunctionValueExpression function:
                RefuseCollectionValue(function.Operand);
                break;
            case SpoConditionalValueExpression choice:
                RefuseCollections(choice.Condition);
                RefuseCollectionValue(choice.WhenTrue);
                RefuseCollectionValue(choice.WhenFalse);
                break;
        }
    }

    private static string? FirstNamed(SpoQuery query, IReadOnlyList<string> withheld) =>
        Names(query.Where, withheld)
            ?? query.OrderBy.Select(o => o.Expression is { } e ? NamesExpr(e, withheld) : Match(o.Column, withheld)).FirstOrDefault(static c => c is not null)
            ?? query.Columns?.FirstOrDefault(withheld.Contains)
            ?? query.SelectExpressions?.Select(e => NamesExpr(e, withheld)).FirstOrDefault(static c => c is not null)
            ?? NamesExpr(query.AggregateExpression, withheld)
            ?? query.Grouping?.Keys.FirstOrDefault(withheld.Contains)
            ?? query.Grouping?.KeyExpressions?.Select(e => NamesExpr(e, withheld)).FirstOrDefault(static c => c is not null)
            ?? query.Grouping?.Outputs.Select(o => o.Expression is { } e ? NamesExpr(e, withheld) : (o.Column is not null && withheld.Contains(o.Column) ? o.Column : null)).FirstOrDefault(static c => c is not null)
            ?? Names(query.Grouping?.Having, withheld);

    // A name that stands for a withheld column: the column itself, or an aggregate over it (a group condition or a group order names it
    // "$Sum:Column"). Returns the column, so the error names the field.
    private static string? Match(string name, IReadOnlyList<string> withheld)
    {
        if (withheld.Contains(name))
            return name;
        if (!Sql.GroupSchema.IsAggregate(name))
            return null;
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && withheld.Contains(name[(colon + 1)..]) ? name[(colon + 1)..] : null;
    }

    /// <summary>Refuses a filter of <paramref name="info"/> that probes a withheld column (SPO1169), for a class of a hierarchy, whose view no table names.</summary>
    public void Refuse(EntityInfo info, SpoPredicate? where)
    {
        if (Unprobed(info) is { } withheld && Names(where, withheld) is { } column)
            throw NotGranted(info, column);
        RefuseCollections(where);
    }

    /// <summary>Refuses an aggregate over a withheld column of <paramref name="info"/> (SPO1169).</summary>
    public void Refuse(EntityInfo info, string column)
    {
        if (Unprobed(info) is { } withheld && withheld.Contains(column))
            throw NotGranted(info, column);
    }

    private static SpoFieldNotGrantedException NotGranted(EntityInfo info, string column) =>
        new(info.Metadata.ClrName, info.Protected.FirstOrDefault(c => c.HashColumn == column) is { } searched
            ? searched.Property.ClrName
            : info.PropertyAt(info.Table.Columns.ToList().FindIndex(c => c.Name == column)).ClrName);

    // The first withheld column a predicate names, or null.
    private static string? Names(SpoPredicate? predicate, IReadOnlyList<string> withheld) => predicate switch
    {
        null => null,
        SpoComparisonPredicate c => Match(c.Column, withheld),
        SpoColumnComparisonPredicate c => Match(c.Column, withheld) ?? Match(c.OtherColumn, withheld),
        SpoStringMatchPredicate s => Match(s.Column, withheld),
        SpoNullCheckPredicate n => Match(n.Column, withheld),
        SpoKeyInPredicate k => k.Columns.FirstOrDefault(withheld.Contains),
        SpoNotPredicate not => Names(not.Operand, withheld),
        SpoAndPredicate and => Names(and.Left, withheld) ?? Names(and.Right, withheld),
        SpoOrPredicate or => Names(or.Left, withheld) ?? Names(or.Right, withheld),
        SpoExpressionComparisonPredicate ec => NamesExpr(ec.Left, withheld) ?? NamesExpr(ec.Right, withheld),
        SpoExpressionNullCheckPredicate en => NamesExpr(en.Expression, withheld),
        SpoCollectionPredicate => null, // the child's own columns, checked against the child's grants (RefuseCollections)
        SpoSubtypePredicate => null, // the subtype's own columns, checked against the subtype's grants (RefuseCollections)
        _ => null,
    };

    private static string? NamesExpr(SpoValueExpression? expr, IReadOnlyList<string> withheld) => expr switch
    {
        null => null,
        SpoColumnValueExpression c => Match(c.Column, withheld),
        SpoConstantValueExpression => null,
        SpoNegateValueExpression n => NamesExpr(n.Operand, withheld),
        SpoFunctionValueExpression f => NamesExpr(f.Operand, withheld),
        RegisteredQueryFunctionExpression f => f.Operands.Select(operand => NamesExpr(operand, withheld)).FirstOrDefault(static name => name is not null),
        SpoArithmeticValueExpression a => NamesExpr(a.Left, withheld) ?? NamesExpr(a.Right, withheld),
        SpoConditionalValueExpression cond => Names(cond.Condition, withheld) ?? NamesExpr(cond.WhenTrue, withheld) ?? NamesExpr(cond.WhenFalse, withheld),
        SpoCoalesceValueExpression coal => NamesExpr(coal.Left, withheld) ?? NamesExpr(coal.Right, withheld),
        _ => null,
    };
}
