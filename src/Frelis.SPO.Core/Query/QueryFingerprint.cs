using System.Text;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// The canonical serialization of the query a <c>ToPageAfter</c> cursor belongs to (card P1.F18.4); a cursor carries its keyed hash, so it
/// is refused for any other query.
/// </summary>
/// <remarks>
/// Built from the normalized query after the row scope was applied, never from SQL text, parameter markers or an expression's
/// <c>ToString()</c>: the entity and its type condition, the reference joins, the keys of the order, and the whole filter tree in prefix
/// order (the tenant and the sorted active companies, soft delete, query filters and global filters, also of the classes a path joins, are in it, and so is the context's security version). Strings are length-prefixed, values go
/// through <see cref="CursorValueCodec"/>, so two different queries have different bytes. Not in it: the page size, the count, the
/// columns read, <c>Include</c>, aliases, and the order of an <c>And</c> or <c>Or</c> (it is not reordered). A filter that differs only
/// in the order of its operands is another query.
/// </remarks>
internal static class QueryFingerprint
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SPO-FP-1");

    /// <summary>The canonical bytes of the query.</summary>
    /// <param name="entity">The entity id of the class the query reads.</param>
    /// <param name="scoped">The query with its row scope, ignoring only the page's own parts.</param>
    /// <param name="keys">The keys of the cursor.</param>
    /// <param name="securityVersion">The security version of the context (card P1.F18.10): a cursor issued before a change of the caller's rights is no longer valid.</param>
    internal static byte[] Canonical(Guid entity, SpoQuery scoped, IReadOnlyList<KeysetKey> keys, long securityVersion = 0)
    {
        var writer = new ByteWriter();
        writer.Raw(Magic);
        writer.Raw(entity.ToByteArray(bigEndian: true));
        Text(writer, scoped.Table.Name);
        Optional(writer, scoped.Table.TypeFilter);
        var references = scoped.References ?? [];
        writer.Leb128(references.Count);
        foreach (var join in references)
        {
            Text(writer, join.Path);
            Text(writer, join.Parent);
            Text(writer, join.ParentColumn);
            Text(writer, join.Table.Name);
            Text(writer, join.Column);
            Optional(writer, join.On);
        }
        writer.Leb128(keys.Count);
        foreach (var key in keys)
        {
            Text(writer, key.Column);
            writer.Byte((byte)(key.Descending ? 1 : 0));
            Text(writer, key.Collation);
            writer.Byte((byte)key.Schema.StorageType);
            writer.Byte((byte)(key.Nullable ? 1 : 0));
        }
        Optional(writer, scoped.Where);
        writer.Raw(BigEndian(securityVersion));
        return writer.ToArray();
    }

    private static byte[] BigEndian(long value)
    {
        var bytes = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    private static void Optional(ByteWriter writer, SpoPredicate? predicate)
    {
        writer.Byte((byte)(predicate is null ? 0 : 1));
        if (predicate is not null)
            Write(writer, predicate);
    }

    // An absent string and an empty one differ.
    private static void Text(ByteWriter writer, string? text)
    {
        if (text is null)
        {
            writer.Byte(0);
            return;
        }
        writer.Byte(1);
        Value(writer, text);
    }

    private static void Value(ByteWriter writer, object? value)
    {
        if (!CursorValueCodec.TryWrite(writer, value, strict: false))
            throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
    }

    private static void Write(ByteWriter writer, SpoPredicate predicate)
    {
        switch (predicate)
        {
            case SpoAndPredicate and:
                writer.Byte(1);
                Write(writer, and.Left);
                Write(writer, and.Right);
                break;
            case SpoOrPredicate or:
                writer.Byte(2);
                Write(writer, or.Left);
                Write(writer, or.Right);
                break;
            case SpoNotPredicate not:
                writer.Byte(3);
                Write(writer, not.Operand);
                break;
            case SpoConstantPredicate constant:
                writer.Byte(4);
                writer.Byte((byte)(constant.Value ? 1 : 0));
                break;
            case SpoNullCheckPredicate check:
                writer.Byte(5);
                Text(writer, check.Column);
                writer.Byte((byte)(check.IsNull ? 1 : 0));
                break;
            case SpoComparisonPredicate comparison:
                writer.Byte(6);
                Text(writer, comparison.Column);
                writer.Byte((byte)comparison.Operator);
                Value(writer, comparison.Value);
                break;
            case SpoColumnComparisonPredicate columns:
                writer.Byte(7);
                Text(writer, columns.Column);
                writer.Byte((byte)columns.Operator);
                Text(writer, columns.OtherColumn);
                break;
            case SpoExpressionComparisonPredicate ec:
                writer.Byte(20);
                ValueExpr(writer, ec.Left);
                writer.Byte((byte)ec.Operator);
                ValueExpr(writer, ec.Right);
                break;
            case SpoExpressionNullCheckPredicate en:
                writer.Byte(21);
                ValueExpr(writer, en.Expression);
                writer.Byte((byte)(en.IsNull ? 1 : 0));
                break;
            case SpoStringMatchPredicate match:
                writer.Byte(8);
                Text(writer, match.Column);
                writer.Byte((byte)match.Kind);
                Value(writer, match.Text);
                break;
            case SpoKeyInPredicate keys:
                writer.Byte(9);
                writer.Leb128(keys.Columns.Count);
                foreach (var column in keys.Columns)
                    Text(writer, column);
                writer.Leb128(keys.Keys.Count);
                foreach (var key in keys.Keys)
                {
                    writer.Leb128(key.Count);
                    foreach (var part in key)
                        Value(writer, part);
                }
                break;
            case SpoSubqueryPredicate subquery:
                writer.Byte(10);
                Text(writer, subquery.Column);
                Text(writer, subquery.Table.Name);
                Text(writer, subquery.SelectColumn);
                Optional(writer, subquery.Where);
                break;
            case SpoTypePredicate type:
                writer.Byte(11);
                Text(writer, type.Column);
                writer.Leb128(type.Types.Count);
                foreach (var id in type.Types)
                    Value(writer, id);
                break;
            case SpoScopePredicate scope:
                writer.Byte(12);
                Text(writer, scope.Column);
                writer.Byte((byte)(scope.AllTenants ? 1 : 0));
                Value(writer, scope.AllTenants ? Guid.Empty : scope.Tenant);
                break;
            case SpoCompanyScopePredicate companies:
                writer.Byte(13);
                Text(writer, companies.Column);
                writer.Byte((byte)(companies.AllCompanies ? 1 : 0));
                writer.Leb128(companies.Companies.Count);
                foreach (var company in companies.Companies)
                    Value(writer, company);
                break;
            case SpoCollectionPredicate { RegisteredAggregate: not null }:
                throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
            case SpoCollectionPredicate collection:
                // Card P1.F18.11: the children's table, their correlation, the quantifier, the inner condition and the scope the row scope built.
                writer.Byte(14);
                writer.Byte((byte)collection.Kind);
                Text(writer, collection.Child.Name);
                Text(writer, collection.ChildColumn);
                Text(writer, collection.OwnerColumn);
                Text(writer, collection.Link?.Name);
                Text(writer, collection.LinkOwnerColumn);
                Text(writer, collection.LinkItemColumn);
                writer.Byte((byte)collection.CountOperator);
                writer.Raw(BigEndian(collection.CountValue));
                if (collection.AggregateColumn is { } aggregate)
                {
                    Text(writer, aggregate);
                    Value(writer, collection.AggregateLimit);
                }
                Optional(writer, collection.Condition);
                Optional(writer, collection.Where);
                Optional(writer, collection.LinkWhere);
                break;
            default:
                // A node this version does not know is not guessed: the cursor would not tell queries apart.
                throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
        }
    }

    private static void ValueExpr(ByteWriter writer, SpoValueExpression expr)
    {
        switch (expr)
        {
            case SpoColumnValueExpression c:
                writer.Byte(1);
                Text(writer, c.Column);
                writer.Byte((byte)c.StorageType);
                break;
            case SpoConstantValueExpression c:
                writer.Byte(2);
                writer.Byte((byte)c.StorageType);
                Value(writer, c.Value);
                break;
            case SpoNegateValueExpression n:
                writer.Byte(3);
                writer.Byte((byte)n.StorageType);
                ValueExpr(writer, n.Operand);
                break;
            case SpoArithmeticValueExpression a:
                writer.Byte(4);
                writer.Byte((byte)a.Operator);
                writer.Byte((byte)a.StorageType);
                ValueExpr(writer, a.Left);
                ValueExpr(writer, a.Right);
                break;
            case SpoConditionalValueExpression cond:
                writer.Byte(5);
                writer.Byte((byte)cond.StorageType);
                Write(writer, cond.Condition);
                ValueExpr(writer, cond.WhenTrue);
                ValueExpr(writer, cond.WhenFalse);
                break;
            case SpoCoalesceValueExpression coal:
                writer.Byte(6);
                writer.Byte((byte)coal.StorageType);
                ValueExpr(writer, coal.Left);
                ValueExpr(writer, coal.Right);
                break;
            case SpoFunctionValueExpression f:
                writer.Byte(7);
                writer.Byte((byte)f.Function);
                writer.Byte((byte)f.StorageType);
                ValueExpr(writer, f.Operand);
                break;
            case SpoCollectionValueExpression { Kind: not SpoCollectionKind.Registered, Binding: { } binding } total:
                writer.Byte(8);
                writer.Byte((byte)total.StorageType);
                Write(writer, binding);
                break;
            default:
                throw SpoQueryNotSupportedException.ForOperator("ToPageAfter");
        }
    }
}
