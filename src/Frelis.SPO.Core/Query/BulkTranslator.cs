using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Checks the shape of a bulk query and translates the <c>Set</c> calls of <c>ExecuteUpdate</c> (D-137, card P1.F22.1). Everything that is
/// not on the short list of what it can render is <c>SPO1013</c>, naming the operator, before any SQL runs.
/// </summary>
internal static class BulkTranslator
{
    private static readonly HashSet<string> AllowedOperators =
    [
        nameof(Queryable.Where), nameof(SpoQueryableExtensions.IncludeDeleted), nameof(SpoQueryableExtensions.OnlyDeleted), nameof(SpoQueryableExtensions.IgnoreFilter),
        nameof(SpoQueryableExtensions.WithoutHooks),
    ];

    /// <summary>The query may be <c>Where</c>, <c>IncludeDeleted</c>, <c>OnlyDeleted</c> and <c>IgnoreFilter</c> over the root, nothing else (no order, paging, include, projection, grouping).</summary>
    public static void CheckShape(Expression expression)
    {
        while (expression is MethodCallExpression { Arguments.Count: > 0 } call)
        {
            if (!AllowedOperators.Contains(call.Method.Name))
                throw SpoQueryNotSupportedException.ForOperator(call.Method.Name);
            expression = call.Arguments[0];
        }
        if (expression is not ConstantExpression)
            throw SpoQueryNotSupportedException.ForOperator(expression.NodeType.ToString());
    }

    /// <summary>The expression without its <c>WithoutHooks</c> calls, which the query translator does not know; whether there was one.</summary>
    public static Expression StripWithoutHooks(Expression expression, out bool withoutHooks)
    {
        var found = false;
        var stripped = Strip(expression, ref found);
        withoutHooks = found;
        return stripped;
    }

    private static Expression Strip(Expression expression, ref bool found)
    {
        if (expression is not MethodCallExpression { Arguments.Count: > 0 } call)
            return expression;
        var source = Strip(call.Arguments[0], ref found);
        if (call.Method.Name == nameof(SpoQueryableExtensions.WithoutHooks))
        {
            found = true;
            return source;
        }
        return ReferenceEquals(source, call.Arguments[0]) ? call : call.Update(call.Object, [source, .. call.Arguments.Skip(1)]);
    }

    /// <summary>Whether the query chain calls <paramref name="name"/>.</summary>
    public static bool Has(Expression expression, string name)
    {
        while (expression is MethodCallExpression { Arguments.Count: > 0 } call)
        {
            if (call.Method.Name == name)
                return true;
            expression = call.Arguments[0];
        }
        return false;
    }

    /// <summary>The columns an assignment reads from the row, for the field-access read check.</summary>
    public static IEnumerable<string> ColumnsRead(BulkValue value) => value switch
    {
        BulkColumn c => [c.Column],
        BulkBinary b => ColumnsRead(b.Left).Concat(ColumnsRead(b.Right)),
        BulkCoalesce c => ColumnsRead(c.Left).Concat(ColumnsRead(c.Right)),
        _ => [],
    };

    /// <summary>The assignments the developer wrote, checked against the class: no key, no system column, no reference, each field once.</summary>
    public static List<BulkAssignment> Sets<T>(SpoSetBuilder<T> builder, EntityInfo info, Func<Type, EntityInfo?> infoFor, List<(EntityInfo Target, object Key)> references) where T : class
    {
        if (builder.Entries.Count == 0)
            throw new ArgumentException(Resources.CoreMessages.BulkNoAssignment, nameof(builder));
        var sets = new List<BulkAssignment>(builder.Entries.Count + 4);
        var seen = new HashSet<int>();
        foreach (var (property, expression, value) in builder.Entries)
        {
            var x = property.Parameters[0];
            var member = QueryTranslator.MemberOf(property.Body, x) ?? throw SpoQueryNotSupportedException.ForOperator(property.Body.NodeType.ToString());
            var index = info.FindColumn(member);
            if (index >= 0 && info.IsProtectedColumn(index))
                throw SpoQueryNotSupportedException.ForProtected(member);
            if (index < 0 || IsProtected(info, index))
                throw SpoQueryNotSupportedException.ForOperator(member);
            if (!seen.Add(index))
                throw SpoQueryNotSupportedException.ForOperator(member);
            var column = info.Table.Columns[index];
            if (info.PropertyAt(index).ReferencedType is { } referenced)
            {
                // A reference is set to an object or to null, as a constant; the row it points to must be readable (checked by the caller).
                if (expression is not null || (value is not null && value is not SPOLiteObject) || infoFor(referenced) is not { KeyColumns.Count: 1 } target)
                    throw SpoQueryNotSupportedException.ForOperator(member);
                if (value is SPOLiteObject targetObject)
                {
                    var key = targetObject.SpoKeyObject ?? throw SpoQueryNotSupportedException.ForValue(column.Name);
                    references.Add((target, key));
                    sets.Add(new BulkAssignment(column.Name, Constant(info, index, key)));
                }
                else
                    sets.Add(new BulkAssignment(column.Name, Constant(info, index, null)));
                continue;
            }
            if (expression is not null)
                new ProtectedReads(expression.Parameters[0], info, infoFor).Visit(expression.Body);
            sets.Add(new BulkAssignment(column.Name, expression is null ? Constant(info, index, value) : Operand(expression.Body, expression.Parameters[0], info, index)));
        }
        return sets;
    }

    // The key, the tenant and company, the audit, soft-delete and version columns are written by Frelis SPO or by nobody.
    private static bool IsProtected(EntityInfo info, int column) =>
        info.IsKeyColumn(column) || column == info.CreatedColumn || column == info.ModifiedColumn || column == info.IsDeletedColumn || column == info.DeletedAtColumn
        || column == info.VersionColumn || column == info.CreatedByColumn || column == info.ModifiedByColumn || column == info.DeletedByColumn
        || column == info.CreatedByIdColumn || column == info.ModifiedByIdColumn || column == info.DeletedByIdColumn
        || info.Sequentials.Any(s => s.Column == column);

    /// <summary>A value as the column stores it, checked like a value of a comparison (UTC, microseconds, decimal size) and like one of a save (declared length).</summary>
    private static BulkConstant Constant(EntityInfo info, int index, object? raw)
    {
        var column = info.Table.Columns[index];
        if (raw is null)
        {
            if (column.IsNullable)
                return new BulkConstant(null);
            var (table, name) = info.StoredName(index);
            throw new SpoNotNullViolationException(table: table, columns: [name], entity: info.Metadata.ClrName);
        }
        // Assignments use the commit's date and time rules. The provider keeps the offset or refuses it, and DateTime must already be UTC.
        var stored = column.StorageType == SpoStorageType.DateTimeOffset
            ? info.ToStored(index, raw)
            : QueryTranslator.CheckedColumnValue(column, isEnum: false, info.ToStored(index, raw));
        if (stored is string value && Data.UnicodeText.HasLoneSurrogate(value))
        {
            var (table, name) = info.StoredName(index);
            throw Data.SpoValueException.TextNotUnicode(table, name).For(info.Metadata.ClrName);
        }
        if (stored is string { } text && column.MaxLength is { } max && text.Length > max)
            throw Data.SpoValueException.TextTooLong(info.Table.Name, column.Name, max).For(info.Metadata.ClrName);
        return new BulkConstant(stored);
    }

    // An expression over the row: stored fields, constants, + - * on integers, and ??.
    private static BulkValue Operand(Expression e, ParameterExpression x, EntityInfo info, int target)
    {
        if (!QueryTranslator.Uses(e, x))
            return Constant(info, target, QueryTranslator.Evaluate(e));
        switch (e)
        {
            // A statement copies what the database holds and runs no conversion, so only one that changes no value is dropped. An integer
            // becomes a decimal only as a column itself: a constant inside a calculation would be converted for the decimal column.
            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } u
                when IsKept(u.Operand.Type, u.Type) && (!IsDecimal(u.Type) || IsDecimal(u.Operand.Type) || QueryTranslator.MemberOf(u.Operand, x) is not null):
                return Operand(u.Operand, x, info, target);
            case UnaryExpression u:
                throw SpoQueryNotSupportedException.ForOperator(u.NodeType.ToString());
            case MemberExpression { Member.Name: "Value", Expression: { } inner } when Nullable.GetUnderlyingType(inner.Type) is not null:
                return Operand(inner, x, info, target);
            case BinaryExpression { NodeType: ExpressionType.Add or ExpressionType.AddChecked } b when IsNumber(b.Type):
                return new BulkBinary('+', Operand(b.Left, x, info, target), Operand(b.Right, x, info, target), RangeChecked: true);
            case BinaryExpression { NodeType: ExpressionType.Subtract or ExpressionType.SubtractChecked } b when IsNumber(b.Type):
                return new BulkBinary('-', Operand(b.Left, x, info, target), Operand(b.Right, x, info, target), RangeChecked: true);
            case BinaryExpression { NodeType: ExpressionType.Multiply or ExpressionType.MultiplyChecked } b when IsNumber(b.Type):
                return new BulkBinary('*', Operand(b.Left, x, info, target), Operand(b.Right, x, info, target), RangeChecked: true);
            case BinaryExpression { NodeType: ExpressionType.Coalesce } b when IsKept(b.Conversion?.Body):
                return new BulkCoalesce(Operand(b.Left, x, info, target), Operand(b.Right, x, info, target));
        }

        if (QueryTranslator.MemberOf(e, x) is { } member)
        {
            var index = info.FindColumn(member);
            if (index < 0 || info.PropertyAt(index).ReferencedType is not null || info.PropertyAt(index).EnumUnderlyingType is not null)
                throw SpoQueryNotSupportedException.ForOperator(member);
            return new BulkColumn(info.Table.Columns[index].Name);
        }
        throw SpoQueryNotSupportedException.ForOperator(e.NodeType.ToString());
    }

    // Every read of an encrypted value in a right side, whatever wraps it (a function, a condition, a cast, a reference path), is refused by
    // name before anything else looks at the expression: the statement would copy the ciphertext, or a value made from it (D-93).
    private sealed class ProtectedReads(ParameterExpression x, EntityInfo info, Func<Type, EntityInfo?> infoFor) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (QueryTranslator.MemberOf(node, x) is { } own && info.FindColumn(own) is var index && info.IsProtectedColumn(index))
                throw SpoQueryNotSupportedException.ForProtected(own);
            if (node.Expression is { } holder && Referenced(holder) is var (target, path) && target.IsProtectedColumn(target.FindColumn(node.Member.Name)))
                throw SpoQueryNotSupportedException.ForProtected(path + "." + node.Member.Name);
            return base.VisitMember(node);
        }

        // The class a chain of references from the row ends in (x.Reference, x.Reference.Reference), and the path to it.
        private (EntityInfo Info, string Path)? Referenced(Expression e)
        {
            while (e is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } u)
                e = u.Operand;
            if (e is not MemberExpression { Expression: { } holder, Member: var member })
                return null;
            var (owner, path) = holder == x ? (info, "") : Referenced(holder) is var (above, to) ? (above, to + ".") : default;
            var column = owner?.FindColumn(member.Name) ?? -1;
            return column >= 0 && owner!.PropertyAt(column).ReferencedType is { } type && infoFor(type) is { } target ? (target, path + member.Name) : null;
        }
    }

    // Whether the conversion of one type into the other keeps every value without computing anything: the same type, to or from object
    // (the columns are checked by their storage later) and an integer into a wider integer or a decimal. A narrowing cast and a
    // conversion an application defines are not: the statement would copy the stored value unconverted.
    private static bool IsKept(Type from, Type to)
    {
        from = Nullable.GetUnderlyingType(from) ?? from;
        to = Nullable.GetUnderlyingType(to) ?? to;
        return from == to || from == typeof(object) || to == typeof(object)
            || (IntegerRank(from) > 0 && (to == typeof(decimal) || IntegerRank(to) >= IntegerRank(from)));
    }

    // The conversion of the left side of ?? into the type of the whole, which the tree keeps apart.
    private static bool IsKept(Expression? conversion)
    {
        for (; conversion is UnaryExpression u; conversion = u.Operand)
        {
            if (!IsKept(u.Operand.Type, u.Type))
                return false;
        }
        return conversion is null or ParameterExpression;
    }

    private static bool IsDecimal(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(decimal);

    private static int IntegerRank(Type type) =>
        type == typeof(byte) ? 1 : type == typeof(short) ? 2 : type == typeof(int) ? 3 : type == typeof(long) ? 4 : 0;

    // Integer arithmetic only: a decimal or floating-point operator, or text concatenation, would differ between providers.
    private static bool IsNumber(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte);
    }
}
