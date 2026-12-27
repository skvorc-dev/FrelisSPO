using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>
/// The SQL of one query shape, rendered once (card P1.F6.15): the text, the structure of the filter it was rendered from, where each
/// parameter comes from, and the paging recipe. A later query of the same shape takes the text and fills the parameters from its own filter
/// values, with no rendering.
/// </summary>
/// <remarks>
/// <para>
/// Immutable and shared across threads. The template does not trust the plan's key: <see cref="TryBind"/> checks the query it is asked to
/// bind against everything the text depends on (table, columns, alias, ordering, the shape of the paging, and the whole structure of the
/// filter tree: every node's kind, column, operator, null state and list length) and answers false for anything else, so the caller renders
/// cold. A template is made only when binding the very query it was rendered from gives exactly the parameters of that rendering, and a
/// filter node outside the supported subset (collections, sub-selects, type predicates, explicit joins, groupings,
/// read shapes) makes no template.
/// </para>
/// <para>
/// The values are converted on every bind by the renderer's own converter, in render order, so a value the converter refuses is refused the same way
/// as in a cold rendering.
/// </para>
/// </remarks>
internal sealed class SelectTemplate
{
    private enum Kind : byte
    {
        Constant, And, Or, Not, NullCheck, Comparison, StringMatch, Scope, CompanyScope, KeyIn, ColumnComparison, KeysetComparison, RowComparison,
    }

    // One node of the filter tree, in the pre-order the renderer visits it: what the node is, and what its text and parameters depend on.
    private readonly record struct Op(Kind Kind, string? Column, SchemaColumn? Schema, int A, int B, string[]? Names = null, SchemaColumn[]? Schemas = null);

    private enum PagingSource : byte
    {
        Constant, Skip, Take,
    }

    // One paging parameter: a constant of the dialect's paging form, or the Skip or Take count (as an int, or as a long when the dialect sends one).
    private readonly record struct PagingParameter(PagingSource Source, bool IsLong, object? Value);

    private struct Cursor(object[] args, SqlValueConverter toStored, string table)
    {
        public int At;
        public int Count;
        public readonly object[] Args = args;
        public readonly SqlValueConverter ToStored = toStored;
        public string Table = table;
    }

    private readonly record struct ReferenceShape(string Path, string? Parent, string ParentColumn, SchemaTable Table, string Column, int End)
    {
        public bool Fits(SpoReferenceJoin join) => join.Scoped && join.HierarchyTarget is null
            && Path == join.Path && Parent == join.Parent && ParentColumn == join.ParentColumn
            && ReferenceEquals(Table, join.Table) && Column == join.Column;
    }

    private readonly SqlRenderer owner;
    private readonly ISqlDialect dialect;
    private readonly string text;
    private readonly SchemaTable table;
    private readonly string[]? columns;
    private readonly string? alias;
    private readonly string[]? withheld;
    private readonly bool distinct;
    private readonly SpoOrdering[] orderBy;
    private readonly int pagingShape;
    private readonly Op[] ops;
    private readonly int endOfWhere;
    private readonly ReferenceShape[] references;
    private readonly bool count;
    private readonly PagingParameter[] paging;
    private readonly int parameterCount;
    private readonly IReadOnlyList<ParameterField?>? parameterFields;

    private SelectTemplate(SqlRenderer owner, ISqlDialect dialect, SpoQuery query, SqlStatement rendered, Op[] ops, int endOfWhere, ReferenceShape[] references, PagingParameter[] paging, bool count)
    {
        (this.owner, this.dialect, this.text, this.ops, this.paging) = (owner, dialect, rendered.Text, ops, paging);
        this.endOfWhere = endOfWhere;
        this.references = references;
        this.count = count;
        parameterCount = rendered.Parameters.Count;
        parameterFields = rendered.ParameterFields;
        table = query.Table;
        columns = query.Columns is null ? null : [.. query.Columns];
        alias = query.Alias;
        withheld = query.Withheld is null ? null : [.. query.Withheld];
        distinct = query.Distinct;
        orderBy = [.. query.OrderBy];
        pagingShape = ShapeOfPaging(query);
    }

    /// <summary>The SQL text this template binds.</summary>
    public string Text => text;

    /// <summary>
    /// Makes the template of <paramref name="query"/>, which was just rendered as <paramref name="rendered"/>; null when its shape is outside
    /// what a template covers or binding it again does not reproduce the rendering exactly.
    /// </summary>
    public static SelectTemplate? TryLearn(SqlRenderer owner, ISqlDialect dialect, SqlValueConverter toStored, SpoQuery query, SqlStatement rendered, bool count)
    {
        if (query.Join is not null || query.Grouping is not null || query.Table.Shape is not null || query.Table.ReadAs is not null
            || query.SelectExpressions is not null || query.AggregateExpression is not null || query.OrderBy.Any(static o => o.Expression is not null))
            return null;
        var ops = new List<Op>(8);
        if (!Describe(query.Where, query.Table, dialect, ops, query.References))
            return null;
        var endOfWhere = ops.Count;
        var references = new ReferenceShape[query.References?.Count ?? 0];
        for (var i = 0; i < references.Length; i++)
        {
            var join = query.References![i];
            if (!join.Scoped || join.HierarchyTarget is not null || join.Table.Shape is not null
                || !Describe(join.On, join.Table, dialect, ops))
                return null;
            references[i] = new ReferenceShape(join.Path, join.Parent, join.ParentColumn, join.Table, join.Column, ops.Count);
        }
        var ordered = query.OrderBy.Count > 0;
        if (!TryRecipe(dialect, query.Skip, query.Take, ordered, out var recipe))
            return null;
        var template = new SelectTemplate(owner, dialect, query, rendered, [.. ops], endOfWhere, references, recipe, count);
        // The proof: the query it was made from binds to exactly the parameters its rendering had.
        return template.TryBind(owner, query, toStored, count, out var again) && Same(again, rendered) ? template : null;
    }

    /// <summary>The statement of <paramref name="query"/> from this template, or false when the query is not of this template's shape.</summary>
    public bool TryBind(SqlRenderer renderer, SpoQuery query, SqlValueConverter toStored, bool count, out SqlStatement statement)
    {
        statement = null!;
        if (!ReferenceEquals(renderer, owner) || count != this.count || !Fits(query))
            return false;
        var cursor = new Cursor(new object[parameterCount], toStored, table.Name);
        // Statement.Select allocates the WHERE parameters, then paging, then the path joins' ON parameters.
        if (!Bind(query.Where, ref cursor) || cursor.At != endOfWhere || !BindPaging(query, ref cursor))
            return false;
        for (var i = 0; i < references.Length; i++)
        {
            var join = query.References![i];
            cursor.Table = join.Table.Name;
            if (!Bind(join.On, ref cursor) || cursor.At != references[i].End)
                return false;
        }
        if (cursor.Count != parameterCount)
            return false;
        statement = new SqlStatement(text, cursor.Args, parameterFields);
        return true;
    }

    /// <summary>Whether two statements have the same text and parameters of the same types and values (verify mode, and the proof a template is made with).</summary>
    public static bool Same(SqlStatement a, SqlStatement b)
    {
        if (!string.Equals(a.Text, b.Text, StringComparison.Ordinal) || a.Parameters.Count != b.Parameters.Count)
            return false;
        for (var i = 0; i < a.Parameters.Count; i++)
        {
            var (x, y) = (a.Parameters[i], b.Parameters[i]);
            if (x.GetType() != y.GetType())
                return false;
            if (x is Array xs)
            {
                var ys = (Array)y;
                if (xs.Length != ys.Length)
                    return false;
                for (var k = 0; k < xs.Length; k++)
                    if (!Equals(xs.GetValue(k), ys.GetValue(k)))
                        return false;
            }
            else if (!Equals(x, y))
            {
                return false;
            }
        }
        return true;
    }

    // What the text depends on besides the filter: the table and columns, alias, ordering, the shape of the paging and the switches.
    private bool Fits(SpoQuery query)
    {
        if (!ReferenceEquals(query.Table, table) || query.Join is not null || query.Grouping is not null
            || query.SelectExpressions is not null || query.AggregateExpression is not null
            || (query.References?.Count ?? 0) != references.Length
            || query.Distinct != distinct || !string.Equals(query.Alias, alias, StringComparison.Ordinal)
            || ShapeOfPaging(query) != pagingShape || !SameNames(query.Columns, columns) || !SameNames(query.Withheld, withheld))
            return false;
        if (query.OrderBy.Count != orderBy.Length)
            return false;
        for (var i = 0; i < orderBy.Length; i++)
            if (!orderBy[i].Equals(query.OrderBy[i]))
                return false;
        for (var i = 0; i < references.Length; i++)
            if (!references[i].Fits(query.References![i]))
                return false;
        return true;
    }

    private static bool SameNames(IReadOnlyList<string>? names, string[]? known)
    {
        if (names is null || known is null)
            return names is null && known is null;
        if (names.Count != known.Length)
            return false;
        for (var i = 0; i < known.Length; i++)
            if (!string.Equals(names[i], known[i], StringComparison.Ordinal))
                return false;
        return true;
    }

    // Skip and Take each as null, zero, negative or positive: the classes a dialect's paging text can depend on.
    private static int ShapeOfPaging(SpoQuery query) => ClassOf(query.Skip) * 4 + ClassOf(query.Take);

    private static int ClassOf(int? count) => count is null ? 0 : count == 0 ? 1 : count < 0 ? 2 : 3;

    // ---- describing the filter (once, at the first rendering) ----

    /// <summary>What a comparison's own value adds to the SQL text: 0 for a parameter, else which of the two fixed values it is.</summary>
    internal static int FixedCode(SpoComparisonPredicate comparison) => !comparison.IsFixed ? 0 : comparison.Value is true ? 2 : 1;

    private static bool Describe(SpoPredicate? predicate, SchemaTable table, ISqlDialect dialect, List<Op> ops, IReadOnlyList<SpoReferenceJoin>? references = null)
    {
        switch (predicate)
        {
            case null:
                return true;
            case SpoConstantPredicate c:
                ops.Add(new Op(Kind.Constant, null, null, c.Value ? 1 : 0, 0));
                return true;
            case SpoAndPredicate a:
                ops.Add(new Op(Kind.And, null, null, 0, 0));
                return Describe(a.Left, table, dialect, ops, references) && Describe(a.Right, table, dialect, ops, references);
            case SpoOrPredicate o:
                ops.Add(new Op(Kind.Or, null, null, 0, 0));
                return Describe(o.Left, table, dialect, ops, references) && Describe(o.Right, table, dialect, ops, references);
            case SpoNotPredicate n:
                ops.Add(new Op(Kind.Not, null, null, 0, 0));
                return Describe(n.Operand, table, dialect, ops, references);
            case SpoNullCheckPredicate n when Find(table, references, n.Column) is { } schema:
                ops.Add(new Op(Kind.NullCheck, n.Column, schema, n.IsNull ? 1 : 0, 0));
                return true;
            case SpoComparisonPredicate c when Find(table, references, c.Column) is { } schema:
                ops.Add(new Op(Kind.Comparison, c.Column, schema, (int)c.Operator, FixedCode(c)));
                return true;
            case SpoKeysetComparisonPredicate k when Find(table, references, k.Column) is { } schema:
                ops.Add(new Op(Kind.KeysetComparison, k.Column, schema, (int)k.Operator, 0, [k.Collation ?? string.Empty]));
                return true;
            case SpoRowComparisonPredicate r:
            {
                var schemas = new SchemaColumn[r.Columns.Count];
                for (var i = 0; i < schemas.Length; i++)
                    if (Find(table, references, r.Columns[i]) is { } found)
                        schemas[i] = found;
                    else
                        return false;
                ops.Add(new Op(Kind.RowComparison, null, null, (int)r.Operator, schemas.Length, [.. r.Columns], schemas));
                return true;
            }
            case SpoStringMatchPredicate s when Find(table, references, s.Column) is { } schema:
                ops.Add(new Op(Kind.StringMatch, s.Column, schema, (int)s.Kind, 0));
                return true;
            case SpoScopePredicate s when Find(table, references, s.Column) is { } schema:
                ops.Add(new Op(Kind.Scope, s.Column, schema, s.AllTenants ? 1 : 0, 0));
                return true;
            case SpoCompanyScopePredicate s when Find(table, references, s.Column) is { } schema:
                ops.Add(new Op(Kind.CompanyScope, s.Column, schema, s.AllCompanies ? -1 : KeyListBuckets.Slots(dialect, s.Companies.Count), 0));
                return true;
            case SpoColumnComparisonPredicate c when Find(table, references, c.Column) is { } left && Find(table, references, c.OtherColumn) is not null:
                ops.Add(new Op(Kind.ColumnComparison, c.Column, left, (int)c.Operator, 0, [c.OtherColumn]));
                return true;
            case SpoKeyInPredicate k when k.Columns.Count > 0:
            {
                var schemas = new SchemaColumn[k.Columns.Count];
                for (var i = 0; i < schemas.Length; i++)
                    if (Find(table, references, k.Columns[i]) is { } found)
                        schemas[i] = found;
                    else
                        return false;
                ops.Add(new Op(Kind.KeyIn, null, null, ListShape(dialect, schemas, k.Keys.Count), k.Columns.Count, [.. k.Columns], schemas));
                return true;
            }
            default:
                return false; // a node a template does not cover: the shape is rendered each time
        }
    }

    private static int ListShape(ISqlDialect dialect, SchemaColumn[] columns, int count) =>
        columns.Length == 1 ? KeyListBuckets.Shape(dialect, columns[0], count) : KeyListBuckets.Slots(dialect, count);

    private static SchemaColumn? Find(SchemaTable table, IReadOnlyList<SpoReferenceJoin>? references, string name)
    {
        for (var i = 0; i < table.Columns.Count; i++)
            if (string.Equals(table.Columns[i].Name, name, StringComparison.Ordinal))
                return table.Columns[i];
        return SqlRenderer.PathColumnOf(references, name);
    }

    // ---- binding the filter (every execution): the same walk, comparing as it goes and producing the parameters in render order ----

    private bool Bind(SpoPredicate? predicate, ref Cursor cursor)
    {
        if (predicate is null)
            return true;
        if (cursor.At >= ops.Length)
            return false;
        ref readonly var op = ref ops[cursor.At];
        switch (predicate)
        {
            case SpoConstantPredicate c:
                if (op.Kind != Kind.Constant || op.A != (c.Value ? 1 : 0))
                    return false;
                cursor.At++;
                return true;
            case SpoAndPredicate a:
                if (op.Kind != Kind.And)
                    return false;
                cursor.At++;
                return Bind(a.Left, ref cursor) && Bind(a.Right, ref cursor);
            case SpoOrPredicate o:
                if (op.Kind != Kind.Or)
                    return false;
                cursor.At++;
                return Bind(o.Left, ref cursor) && Bind(o.Right, ref cursor);
            case SpoNotPredicate n:
                if (op.Kind != Kind.Not)
                    return false;
                cursor.At++;
                return Bind(n.Operand, ref cursor);
            case SpoNullCheckPredicate n:
                if (op.Kind != Kind.NullCheck || op.A != (n.IsNull ? 1 : 0) || !string.Equals(op.Column, n.Column, StringComparison.Ordinal))
                    return false;
                cursor.At++;
                return true;
            case SpoComparisonPredicate c:
                if (op.Kind != Kind.Comparison || op.A != (int)c.Operator || op.B != FixedCode(c) || !string.Equals(op.Column, c.Column, StringComparison.Ordinal))
                    return false;
                cursor.At++;
                if (c.IsFixed)
                    return true; // part of the text, no parameter
                if (cursor.Count >= cursor.Args.Length)
                    return false;
                cursor.Args[cursor.Count++] = SqlRenderer.QueryValue(cursor.ToStored, op.Schema!, c.Value, cursor.Table);
                return true;
            case SpoKeysetComparisonPredicate k:
                if (op.Kind != Kind.KeysetComparison || op.A != (int)k.Operator || !string.Equals(op.Column, k.Column, StringComparison.Ordinal)
                    || !string.Equals(op.Names![0], k.Collation ?? string.Empty, StringComparison.Ordinal) || cursor.Count >= cursor.Args.Length)
                    return false;
                cursor.At++;
                cursor.Args[cursor.Count++] = SqlRenderer.QueryValue(cursor.ToStored, op.Schema!, k.Value, cursor.Table);
                return true;
            case SpoRowComparisonPredicate r:
                if (op.Kind != Kind.RowComparison || op.A != (int)r.Operator || op.B != r.Columns.Count
                    || op.B != r.Values.Count || cursor.Count + op.B > cursor.Args.Length || !SameNames(r.Columns, op.Names))
                    return false;
                cursor.At++;
                for (var i = 0; i < op.B; i++)
                    cursor.Args[cursor.Count++] = SqlRenderer.QueryValue(cursor.ToStored, op.Schemas![i], r.Values[i], cursor.Table);
                return true;
            case SpoStringMatchPredicate s:
                if (op.Kind != Kind.StringMatch || op.A != (int)s.Kind || !string.Equals(op.Column, s.Column, StringComparison.Ordinal) || cursor.Count >= cursor.Args.Length)
                    return false;
                cursor.At++;
                Data.UnicodeText.Refuse(s.Text, cursor.Table, op.Schema!.Name);
                cursor.Args[cursor.Count++] = s.Text;
                return true;
            case SpoScopePredicate s:
                if (op.Kind != Kind.Scope || op.A != (s.AllTenants ? 1 : 0) || !string.Equals(op.Column, s.Column, StringComparison.Ordinal))
                    return false;
                cursor.At++;
                if (s.AllTenants)
                    return true;
                if (cursor.Count >= cursor.Args.Length)
                    return false;
                cursor.Args[cursor.Count++] = cursor.ToStored(op.Schema!, s.Tenant, cursor.Table);
                return true;
            case SpoCompanyScopePredicate s:
                if (op.Kind != Kind.CompanyScope || op.A != (s.AllCompanies ? -1 : KeyListBuckets.Slots(dialect, s.Companies.Count)) || !string.Equals(op.Column, s.Column, StringComparison.Ordinal))
                    return false;
                cursor.At++;
                return s.AllCompanies || BindCompanies(s.Companies, op.Schema!, ref cursor);
            case SpoColumnComparisonPredicate c:
                if (op.Kind != Kind.ColumnComparison || op.A != (int)c.Operator || !string.Equals(op.Column, c.Column, StringComparison.Ordinal)
                    || !string.Equals(op.Names![0], c.OtherColumn, StringComparison.Ordinal))
                    return false;
                cursor.At++;
                return true;
            case SpoKeyInPredicate k:
                if (op.Kind != Kind.KeyIn || op.A != ListShape(dialect, op.Schemas!, k.Keys.Count) || op.B != k.Columns.Count)
                    return false;
                for (var i = 0; i < op.B; i++)
                    if (!string.Equals(op.Names![i], k.Columns[i], StringComparison.Ordinal))
                        return false;
                cursor.At++;
                return BindKeys(k, op.Schemas!, ref cursor);
            default:
                return false;
        }
    }

    // The parameters of the active companies, as the renderer's key list makes them: one array where the dialect sends key lists as arrays, else one each.
    private bool BindCompanies(IReadOnlyList<Guid> companies, SchemaColumn column, ref Cursor cursor)
    {
        if (companies.Count == 0)
            return true; // an empty set renders as FALSE, with no parameter
        if (dialect.KeyListsAreArrays)
        {
            if (cursor.Count >= cursor.Args.Length)
                return false;
            Array? array = null;
            for (var i = 0; i < companies.Count; i++)
            {
                var stored = cursor.ToStored(column, companies[i], cursor.Table);
                array ??= SqlRenderer.NewKeyArray(stored.GetType(), companies.Count);
                if (stored.GetType() != array.GetType().GetElementType())
                    throw new ArgumentException(nameof(SpoKeyInPredicate.Keys), "predicate");
                array.SetValue(stored, i);
            }
            cursor.Args[cursor.Count++] = array!; // Safe: at least one company.
            return true;
        }
        var slots = KeyListBuckets.Slots(dialect, companies.Count);
        if (cursor.Count + slots > cursor.Args.Length)
            return false;
        // The slots of a padded list repeat the last company, as the renderer's do.
        for (var i = 0; i < slots; i++)
            cursor.Args[cursor.Count++] = cursor.ToStored(column, companies[Math.Min(i, companies.Count - 1)], cursor.Table);
        return true;
    }

    private bool BindKeys(SpoKeyInPredicate predicate, SchemaColumn[] schemas, ref Cursor cursor)
    {
        if (predicate.Keys.Count == 0)
            return true; // an empty list renders as FALSE, with no parameter
        if (schemas.Length == 1 && dialect.KeyListIsArray(schemas[0]))
        {
            if (cursor.Count >= cursor.Args.Length)
                return false;
            cursor.Args[cursor.Count++] = SqlRenderer.KeyListParameter(dialect, cursor.ToStored, schemas[0], predicate.Keys, cursor.Table);
            return true;
        }
        var slots = KeyListBuckets.Slots(dialect, predicate.Keys.Count);
        for (var row = 0; row < slots; row++)
        {
            // The slots of a padded list repeat the last key, as the renderer's do.
            var key = predicate.Keys[Math.Min(row, predicate.Keys.Count - 1)];
            if (key.Count != schemas.Length || key.Any(static v => v is null))
                throw new ArgumentException(nameof(SpoKeyInPredicate.Keys), "predicate");
            if (cursor.Count + schemas.Length > cursor.Args.Length)
                return false;
            for (var i = 0; i < schemas.Length; i++)
                cursor.Args[cursor.Count++] = SqlRenderer.QueryValue(cursor.ToStored, schemas[i], key[i], cursor.Table);
        }
        return true;
    }

    // ---- paging ----

    private bool BindPaging(SpoQuery query, ref Cursor cursor)
    {
        if (cursor.Count + paging.Length > cursor.Args.Length)
            return false;
        foreach (var parameter in paging)
        {
            // Safe: a Skip or Take parameter exists only when that count was not null when the template was made, and the paging shape is the same.
            cursor.Args[cursor.Count++] = parameter.Source switch
            {
                PagingSource.Skip => parameter.IsLong ? (object)(long)query.Skip!.Value : query.Skip!.Value, // boxed as the dialect boxes it: an int stays an int
                PagingSource.Take => parameter.IsLong ? (object)(long)query.Take!.Value : query.Take!.Value,
                _ => parameter.Value!,
            };
        }
        return true;
    }

    // What the dialect's paging asks for as parameters, as functions of Skip and Take. The dialect is asked twice with other counts of the same
    // classes: a parameter that follows a count differs between the two asks, a constant of the paging form does not, and anything else is no recipe.
    private static bool TryRecipe(ISqlDialect dialect, int? skip, int? take, bool ordered, out PagingParameter[] recipe)
    {
        recipe = [];
        if (skip is null && take is null)
            return true;
        var (skipA, skipB) = Probe(skip, 11, 23, -3, -13);
        var (takeA, takeB) = Probe(take, 7, 19, -5, -15);
        var first = Ask(dialect, skipA, takeA, ordered);
        var second = Ask(dialect, skipB, takeB, ordered);
        if (first.Count != second.Count)
            return false;
        var result = new PagingParameter[first.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var (a, b) = (first[i], second[i]);
            if (a.GetType() != b.GetType())
                return false;
            if (Equals(a, b))
                result[i] = new PagingParameter(PagingSource.Constant, false, a);
            else if (skipA is not null && AsLong(a) == skipA && AsLong(b) == skipB && IsCount(a))
                result[i] = new PagingParameter(PagingSource.Skip, a is long, null);
            else if (takeA is not null && AsLong(a) == takeA && AsLong(b) == takeB && IsCount(a))
                result[i] = new PagingParameter(PagingSource.Take, a is long, null);
            else
                return false;
        }
        recipe = result;
        return true;
    }

    private static (int?, int?) Probe(int? count, int positiveA, int positiveB, int negativeA, int negativeB) =>
        count is null ? (null, null) : count == 0 ? (0, 0) : count < 0 ? (negativeA, negativeB) : (positiveA, positiveB);

    private static bool IsCount(object value) => value is int or long;

    private static long? AsLong(object value) => value switch
    {
        int i => i,
        long l => l,
        _ => null,
    };

    private static List<object> Ask(ISqlDialect dialect, int? skip, int? take, bool ordered)
    {
        var asked = new List<object>(2);
        _ = dialect.Paging(skip, take, value =>
        {
            asked.Add(value);
            return dialect.ParameterMarker(asked.Count - 1);
        }, ordered, static () => string.Empty);
        return asked;
    }
}
