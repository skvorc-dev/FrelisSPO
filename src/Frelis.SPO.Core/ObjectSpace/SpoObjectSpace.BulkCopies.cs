using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// What a set statement may copy from a column of the row into another (#557).
internal sealed partial class SpoObjectSpace
{
    // The database copies the stored value as it is: nothing is converted, rounded or checked against the declared size, and SQLite checks
    // nothing at all. So a column must fit the one it goes into by declaration, whatever the rows hold today, before any statement.
    // Constants are converted for the column that is set (BulkTranslator.Constant); text lengths are RefuseTooLongSets.
    private void RefuseUnfitCopies(EntityInfo info, List<BulkAssignment> sets)
    {
        var existing = (connection as IExistingColumnConnection)?.ExistingColumns;
        foreach (var assignment in sets)
            Check(assignment.Value, Ordinal(assignment.Column));

        int Ordinal(string name)
        {
            var column = 0;
            while (info.Table.Columns[column].Name != name)
                column++;
            return column;
        }

        // The column as the database holds it, which on an adopted or checked database may differ from the created form.
        SchemaColumn Stored(int column) => existing?.Bind(info.Table, info.Table.Columns[column], column) ?? info.Table.Columns[column];

        void Check(BulkValue value, int target)
        {
            switch (value)
            {
                case BulkColumn c:
                    CheckCopy(info, Stored(Ordinal(c.Column)), Stored(target), target);
                    break;
                case BulkCoalesce c:
                    Check(c.Left, target);
                    Check(c.Right, target);
                    break;
                case BulkBinary b:
                    // Arithmetic is integer arithmetic: its result has no declared size and no other stored form.
                    if (info.PropertyAt(target).EnumUnderlyingType is not null || info.Table.Columns[target].StorageType is not (SpoStorageType.Int32 or SpoStorageType.Int64))
                        throw SpoQueryNotSupportedException.ForOperator("arithmetic");
                    Check(b.Left, target);
                    Check(b.Right, target);
                    break;
            }
        }
    }

    private static void CheckCopy(EntityInfo info, SchemaColumn from, SchemaColumn to, int target)
    {
        if (info.PropertyAt(target).EnumUnderlyingType is not null)
            throw SpoQueryNotSupportedException.ForOperator(from.Name);
        var integer = from.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64;
        var sameWay = to.StorageType switch
        {
            SpoStorageType.Int64 => integer,
            SpoStorageType.Decimal => integer || (from.StorageType == SpoStorageType.Decimal && IsScaled(from) == IsScaled(to)),
            _ => from.StorageType == to.StorageType && SameForm(from, to),
        };

        // The declared size first, with the code a commit gives a decimal that does not fit (D-67); an integer has 10 or 19 digits.
        if (to.StorageType == SpoStorageType.Decimal && (integer || from.StorageType == SpoStorageType.Decimal) && DecimalSize(to) is var (precision, scale))
        {
            var source = integer ? (Precision: from.StorageType == SpoStorageType.Int32 ? 10 : 19, Scale: 0) : DecimalSize(from);
            if (source is not var (digits, fraction) || fraction > scale || digits - fraction > precision - scale)
            {
                var (table, name) = info.StoredName(target);
                throw SpoValueException.DecimalNotRepresentable(table, name);
            }

            // A commit writes exactly the declared scale. The copy would keep the source's: another number in a scaled integer, and in
            // text a second form of the same number, which a unique index does not see as equal. One rule for every provider.
            sameWay &= fraction == scale;
        }

        if (!sameWay)
            throw SpoQueryNotSupportedException.ForOperator(from.Name);
    }

    // The declared size, or for an existing numeric column without one the size the database gives it, which a commit keeps to as well.
    private static (int Precision, int Scale)? DecimalSize(SchemaColumn column) =>
        column is { Precision: { } precision, Scale: { } scale } ? (precision, scale)
        : column.ExistingStorage is { Kind: ExistingColumnKind.Decimal, Size: { } size, Scale: { } places } ? (size, places)
        : null;

    private static bool IsScaled(SchemaColumn column) => column.ExistingStorage?.Kind switch
    {
        ExistingColumnKind.SqliteScaledDecimal => true,
        ExistingColumnKind.SqliteDecimalText => false,
        _ => column.IsScaledInteger,
    };

    // Whether two columns of one storage type hold a value in the same form.
    private static bool SameForm(SchemaColumn from, SchemaColumn to)
    {
        var source = from.ExistingStorage;
        var target = to.ExistingStorage;
        return to.StorageType switch
        {
            SpoStorageType.Boolean => IsNumber(source) == IsNumber(target),
            SpoStorageType.String => source?.Kind is ExistingColumnKind.FixedText == target?.Kind is ExistingColumnKind.FixedText,
            SpoStorageType.Guid => IsText(source) == IsText(target) && (IsText(source) || from.GuidFormat == to.GuidFormat),
            // An existing time column may hold fewer fraction digits than the source, and the database would round.
            SpoStorageType.DateTime => source?.Kind == target?.Kind && (source is null
                ? from.DateTimeFormat == to.DateTimeFormat
                : (source.Value.Size ?? 6) <= (target!.Value.Size ?? 6)), // Safe: the kinds are equal, so the target has a storage too
            SpoStorageType.DateTimeOffset => from.DateTimeOffsetFormat == to.DateTimeOffsetFormat,
            _ => true,
        };

        static bool IsNumber(ExistingColumnStorage? storage) => storage?.Kind is ExistingColumnKind.Byte or ExistingColumnKind.Int16 or ExistingColumnKind.Int32;

        static bool IsText(ExistingColumnStorage? storage) =>
            storage?.Kind is ExistingColumnKind.Text or ExistingColumnKind.BoundedText or ExistingColumnKind.FixedText;
    }
}
