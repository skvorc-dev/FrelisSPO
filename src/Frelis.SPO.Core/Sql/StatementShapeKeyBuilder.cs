using System.Text;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Sql;

/// <summary>What a cached statement does; part of every key.</summary>
internal enum StatementOperation : byte
{
    SelectByKey = 1,
    SelectWhere = 2,
}

/// <summary>
/// Writes a <see cref="StatementShapeKey"/> (card P1.F6b.1): an ordered tuple of the operation, the lock clause, the context shape, the
/// entity's id, the fingerprint of its filter pipeline, its field-access mask and its include-deleted state.
/// </summary>
/// <remarks>
/// A part that cannot be written safely (an unknown filter node) calls <see cref="MarkUncacheable"/> or throws through
/// <see cref="Filters"/>'s own check; <see cref="TryBuild"/> then returns false and the caller renders the statement as it did before the
/// cache, never under a coarser key. Values are never written: a constant, a captured value or a context value is lifted to a parameter, and
/// only its type and its null-ness (which change the text) enter the key.
/// </remarks>
internal sealed class StatementShapeKeyBuilder
{
    private readonly MemoryStream stream = new();
    private bool uncacheable;

    /// <summary>The company-list bucket of a context: 0, 1, 2, 4, 8, 16, 32, 64, then steps of 128.</summary>
    internal static int CompanyBucket(int count) => KeyListBuckets.Slots(count);

    public StatementShapeKeyBuilder Operation(StatementOperation operation) => Byte(1, (byte)operation);

    /// <summary>The lock clause: 0 for none, otherwise the provider-neutral lock mode's number.</summary>
    public StatementShapeKeyBuilder LockClause(int clause) => Byte(2, (byte)clause);

    /// <summary>The context shape: tenant mode, company mode and the bucket of the active-company list.</summary>
    public StatementShapeKeyBuilder Context(bool tenantMode, bool companyMode, int activeCompanies)
    {
        Byte(3, (byte)((tenantMode ? 1 : 0) | (companyMode ? 2 : 0)));
        return Int(CompanyBucket(activeCompanies));
    }

    public StatementShapeKeyBuilder Entity(Guid id)
    {
        Byte(4, 0);
        Span<byte> buffer = stackalloc byte[16];
        id.TryWriteBytes(buffer);
        stream.Write(buffer);
        return this;
    }

    /// <summary>The field-access mask: which columns are not granted for read; null when every one is.</summary>
    public StatementShapeKeyBuilder FieldMask(IReadOnlyList<bool>? readDenied)
    {
        Byte(6, (byte)(readDenied is null ? 0 : 1));
        if (readDenied is null)
            return this;
        Int(readDenied.Count);
        byte current = 0;
        for (var i = 0; i < readDenied.Count; i++)
        {
            if (readDenied[i])
                current |= (byte)(1 << (i % 8));
            if (i % 8 == 7 || i == readDenied.Count - 1)
            {
                stream.WriteByte(current);
                current = 0;
            }
        }
        return this;
    }

    public StatementShapeKeyBuilder IncludeDeleted(bool include) => Byte(7, (byte)(include ? 1 : 0));

    /// <summary>Free text that is part of the shape (a name of the pipeline, never a value).</summary>
    public StatementShapeKeyBuilder Text(string text)
    {
        Byte(8, 0);
        var data = Encoding.UTF8.GetBytes(text);
        Int(data.Length);
        stream.Write(data);
        return this;
    }

    /// <summary>
    /// The fingerprint of a filter pipeline's predicate: node kinds, columns, operators and the types and null-ness of operands, with every
    /// value lifted. A node this method does not know marks the key uncacheable.
    /// </summary>
    public StatementShapeKeyBuilder Filters(SpoPredicate? predicate)
    {
        Byte(5, (byte)(predicate is null ? 0 : 1));
        if (predicate is not null)
            Write(predicate);
        return this;
    }

    /// <summary>The shape cannot be keyed safely: the build fails and the caller renders as before.</summary>
    public StatementShapeKeyBuilder MarkUncacheable()
    {
        uncacheable = true;
        return this;
    }

    /// <summary>The key, or false when a part could not be written safely.</summary>
    public bool TryBuild([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out StatementShapeKey? key)
    {
        key = uncacheable ? null : new StatementShapeKey(stream.ToArray());
        return key is not null;
    }

    /// <summary>The bytes of the key built so far, or false when a part could not be written safely.</summary>
    public bool TryBuildBytes([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? bytes)
    {
        bytes = uncacheable ? null : stream.ToArray();
        return bytes is not null;
    }

    private StatementShapeKeyBuilder Byte(byte tag, byte value)
    {
        stream.WriteByte(tag);
        stream.WriteByte(value);
        return this;
    }

    private StatementShapeKeyBuilder Int(int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BitConverter.TryWriteBytes(buffer, value);
        stream.Write(buffer);
        return this;
    }

    // Names are validated model identifiers. Lengths and null markers keep adjacent shape parts distinct.
    public StatementShapeKeyBuilder CursorSelect(SpoQuery query)
    {
        Text(query.Table.Name);
        Text(query.Alias ?? string.Empty);
        Names(query.Columns);
        Names(query.Withheld);
        Int(query.OrderBy.Count);
        foreach (var ordering in query.OrderBy)
        {
            Name(ordering.Column);
            Name(ordering.Collation ?? string.Empty);
            Int(ordering.Descending ? 1 : 0);
        }
        Int(query.Distinct ? 1 : 0);
        return Filters(query.Where);
    }

    private void Names(IReadOnlyList<string>? names)
    {
        Int(names?.Count ?? -1);
        foreach (var name in names ?? [])
            Name(name);
    }

    private void Name(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        Int(data.Length);
        stream.Write(data);
    }

    // One tag byte per node kind, so two different trees can never produce the same bytes.
    private void Write(SpoPredicate predicate)
    {
        switch (predicate)
        {
            case SpoAndPredicate and:
                stream.WriteByte(1);
                Write(and.Left);
                Write(and.Right);
                break;
            case SpoOrPredicate or:
                stream.WriteByte(2);
                Write(or.Left);
                Write(or.Right);
                break;
            case SpoNotPredicate not:
                stream.WriteByte(3);
                Write(not.Operand);
                break;
            case SpoConstantPredicate constant:
                stream.WriteByte(4);
                stream.WriteByte((byte)(constant.Value ? 1 : 0)); // a folded boolean decides the text
                break;
            case SpoNullCheckPredicate check:
                stream.WriteByte(5);
                Name(check.Column);
                stream.WriteByte((byte)(check.IsNull ? 1 : 0));
                break;
            case SpoComparisonPredicate comparison:
                stream.WriteByte(6);
                Name(comparison.Column);
                stream.WriteByte((byte)comparison.Operator);
                Name(comparison.Value.GetType().FullName ?? comparison.Value.GetType().Name); // the value itself is a parameter
                stream.WriteByte((byte)SelectTemplate.FixedCode(comparison)); // but a value the framework writes is part of the text
                break;
            case SpoStringMatchPredicate match:
                stream.WriteByte(7);
                Name(match.Column);
                stream.WriteByte((byte)match.Kind);
                stream.WriteByte((byte)(match.Text.Length == 0 ? 0 : 1)); // an empty pattern may render differently
                break;
            case SpoKeyInPredicate keys:
                stream.WriteByte(8);
                Int(keys.Columns.Count);
                foreach (var column in keys.Columns)
                    Name(column);
                Int(keys.Keys.Count); // the length of an IN list is part of the text
                break;
            case SpoScopePredicate scope:
                stream.WriteByte(9);
                Name(scope.Column);
                stream.WriteByte((byte)(scope.AllTenants ? 1 : 0)); // the tenant is a parameter, never part of the key
                break;
            case SpoCompanyScopePredicate companies:
                stream.WriteByte(10);
                Name(companies.Column);
                stream.WriteByte((byte)(companies.AllCompanies ? 1 : 0));
                Int(CompanyBucket(companies.Companies.Count));
                break;
            case SpoSubqueryPredicate subquery:
                stream.WriteByte(11);
                Name(subquery.Column);
                Name(subquery.Table.Name);
                Name(subquery.SelectColumn);
                stream.WriteByte((byte)(subquery.Where is null ? 0 : 1));
                if (subquery.Where is not null)
                    Write(subquery.Where);
                break;
            case SpoKeyedExistsPredicate exists:
                stream.WriteByte(13);
                Name(exists.Table.Name);
                Names(exists.Table.PrimaryKey);
                if (exists.Table.Shape is not { } shape)
                {
                    MarkUncacheable();
                    break;
                }
                Int(shape.Levels.Count);
                foreach (var level in shape.Levels)
                {
                    Name(level.Table.Name);
                    Names(level.Table.PrimaryKey);
                    Int(level.Required ? 1 : 0);
                }
                Int(exists.Table.Columns.Count);
                for (var i = 0; i < exists.Table.Columns.Count; i++)
                {
                    Name(exists.Table.Columns[i].Name);
                    Int(shape.LevelOfColumn[i]);
                }
                stream.WriteByte((byte)(exists.Where is null ? 0 : 1));
                if (exists.Where is not null)
                    Write(exists.Where);
                break;
            case SpoColumnComparisonPredicate columns:
                stream.WriteByte(12);
                Name(columns.Column);
                stream.WriteByte((byte)columns.Operator);
                Name(columns.OtherColumn);
                break;
            case SpoKeysetComparisonPredicate keyset:
                stream.WriteByte(14);
                Name(keyset.Column);
                stream.WriteByte((byte)keyset.Operator);
                Name(keyset.Collation ?? string.Empty);
                break;
            case SpoRowComparisonPredicate row:
                stream.WriteByte(15);
                Names(row.Columns);
                stream.WriteByte((byte)row.Operator);
                break;
            default:
                uncacheable = true; // an unknown node: fail closed
                break;
        }
    }
}
