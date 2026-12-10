using System.Data;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Provider.SqlServer.Schema;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>
/// Creates parameters with an explicit SQL type, the column's declared size and the column's precision and scale, never the value's
/// (card P1.F12.3): the server then keeps one plan for a statement, whatever the length of a string or the digits of a number.
/// </summary>
/// <summary>
/// A stored value together with its column and the column's declared text length, as the boxed path hands it to a command.
/// <paramref name="Rendered"/> marks a value of a rendered statement (a query filter, a bulk statement): the renderer does not know the
/// column's length, so a text of it is sent as <c>nvarchar(4000)</c> and not as <c>nvarchar(max)</c> (card P1.F6.A16).
/// </summary>
internal sealed record SqlServerBound(SchemaColumn Column, object Value, int TextLength, bool Rendered = false) : Frelis.SPO.Core.Sql.IBoundValue;

internal static class SqlServerParameters
{
    private const int InlineTextLength = 4000;

    /// <summary>
    /// A parameter for a value of a statement: with the column's type and size when the value came with its column
    /// (<see cref="SqlServerBound"/>), otherwise with a type taken from the value. A text without a column is
    /// <c>nvarchar(4000)</c>, or <c>nvarchar(max)</c> when it is longer, so its length does not make a new plan.
    /// </summary>
    public static SqlParameter FromValue(string name, object value)
    {
        if (value is SqlServerBound bound)
        {
            // A text longer than its bounded column is only ever a value to look up (a saved one was refused before): it keeps its
            // length, so it finds nothing. With the column's size the driver would cut it and it could match another row.
            var size = bound.Value is string looked && looked.Length > Math.Abs(bound.TextLength) ? 0 : bound.TextLength;
            // A MAX parameter compared with a bounded column keeps the server from using the predicate in the index seek or scan: it
            // filters every row afterwards (card P1.F6.A16). Up to 4000 characters the parameter is nvarchar(4000), one plan for every
            // length, and never shorter than the value, so the driver cuts nothing; a longer text stays nvarchar(max).
            if (size == 0 && bound.Rendered && bound.Value is string text && text.Length <= InlineTextLength)
                size = InlineTextLength;
            var parameter = Create(name, bound.Column, size);
            parameter.Value = bound.Value;
            return parameter;
        }
        return value switch
        {
            string text => new SqlParameter(name, SqlDbType.NVarChar, text.Length <= InlineTextLength ? InlineTextLength : Unbounded) { Value = text },
            int number => new SqlParameter(name, SqlDbType.Int) { Value = number },
            long number => new SqlParameter(name, SqlDbType.BigInt) { Value = number },
            bool flag => new SqlParameter(name, SqlDbType.Bit) { Value = flag },
            double number => new SqlParameter(name, SqlDbType.Float) { Value = number },
            Guid guid => new SqlParameter(name, SqlDbType.UniqueIdentifier) { Value = guid },
            DateTime time => new SqlParameter(name, SqlDbType.DateTime2) { Scale = FractionDigits, Value = time },
            DateOnly date => new SqlParameter(name, SqlDbType.Date) { Value = date },
            TimeOnly time => new SqlParameter(name, SqlDbType.Time) { Scale = FractionDigits, Value = time },
            byte[] bytes => new SqlParameter(name, SqlDbType.VarBinary, Unbounded) { Value = bytes },
            _ => new SqlParameter(name, value),
        };
    }

    private const int Unbounded = -1;
    private const byte FractionDigits = 6;

    /// <summary>
    /// The declared text length of a column for the binding: its characters, or 0 for <c>nvarchar(max)</c> and for a column that is
    /// not text. The sign says how the column compares: positive for a column of a key, a unique key, a unique index or a reference, where
    /// a trailing space is refused too (<see cref="Checked"/>); negative for a bounded column that is none of these (a declared
    /// length, D-130), where only the length is checked.
    /// </summary>
    public static int TextLength(SchemaTable table, SchemaColumn column)
    {
        if (!SqlServerIndexSizes.IsText(column) || SqlServerIndexSizes.StringLength(table, column) is not { } length)
            return 0;
        return column.EnumFormat.IsText() || SqlServerIndexSizes.IsIndexed(table, column.Name) || InUniqueIndex(table, column.Name) ? length : -length;
    }

    // A unique index compares like a unique key: 'A ' would collide with 'A' there.
    private static bool InUniqueIndex(SchemaTable table, string column)
    {
        foreach (var index in table.Indexes)
        {
            if (index.IsUnique && index.Columns.Contains(column, StringComparer.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>A parameter for a value of <paramref name="column"/>; <paramref name="textLength"/> is the column's declared text length, or 0.</summary>
    public static SqlParameter Create(string name, SchemaColumn column, int textLength)
    {
        if (column.ExistingStorage is { } storage)
            return ForExistingColumn(name, storage);
        if (column.EnumFormat.IsText() || column.StorageType == SpoStorageType.String)
            return new SqlParameter(name, SqlDbType.NVarChar, textLength != 0 ? Math.Abs(textLength) : Unbounded);
        return column.StorageType switch
        {
            SpoStorageType.Boolean => new SqlParameter(name, SqlDbType.Bit),
            SpoStorageType.Int32 => new SqlParameter(name, SqlDbType.Int),
            SpoStorageType.Int64 => new SqlParameter(name, SqlDbType.BigInt),
            SpoStorageType.Double => new SqlParameter(name, SqlDbType.Float),
            // Safe: the activation check refuses a decimal column without a precision or with one above 28, so both fit a byte.
            SpoStorageType.Decimal => new SqlParameter(name, SqlDbType.Decimal)
            {
                Precision = (byte)(column.Precision ?? SqlServerActivationChecks.MaximumDecimalPrecision),
                Scale = (byte)(column.Scale ?? 0),
            },
            SpoStorageType.Guid => new SqlParameter(name, SqlDbType.UniqueIdentifier),
            SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => new SqlParameter(name, SqlDbType.DateTime2) { Scale = FractionDigits },
            SpoStorageType.Binary => new SqlParameter(name, SqlDbType.VarBinary, Unbounded),
            SpoStorageType.DateOnly => new SqlParameter(name, SqlDbType.Date),
            SpoStorageType.TimeOnly => new SqlParameter(name, SqlDbType.Time) { Scale = FractionDigits },
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    private static SqlParameter ForExistingColumn(string name, ExistingColumnStorage storage) => storage.Kind switch
    {
        ExistingColumnKind.Int16 => new SqlParameter(name, SqlDbType.SmallInt),
        ExistingColumnKind.Int32 => new SqlParameter(name, SqlDbType.Int),
        ExistingColumnKind.Int64 => new SqlParameter(name, SqlDbType.BigInt),
        ExistingColumnKind.Byte => new SqlParameter(name, SqlDbType.TinyInt),
        ExistingColumnKind.BoundedText => new SqlParameter(name, SqlDbType.NVarChar, storage.Size.GetValueOrDefault(-1)),
        ExistingColumnKind.FixedText => new SqlParameter(name, SqlDbType.NChar, storage.Size.GetValueOrDefault()),
        ExistingColumnKind.Decimal => new SqlParameter(name, SqlDbType.Decimal)
        {
            Precision = (byte)storage.Size.GetValueOrDefault(),
            Scale = (byte)storage.Scale.GetValueOrDefault(),
        },
        ExistingColumnKind.Timestamp => new SqlParameter(name, SqlDbType.DateTime2) { Scale = (byte)storage.Size.GetValueOrDefault(FractionDigits) },
        ExistingColumnKind.DateTime => new SqlParameter(name, SqlDbType.DateTime),
        ExistingColumnKind.DateTimeOffset => new SqlParameter(name, SqlDbType.DateTimeOffset) { Scale = (byte)storage.Size.GetValueOrDefault(FractionDigits) },
        _ => throw new InvalidOperationException("The existing SQL Server column has no parameter type."),
    };

    /// <summary>
    /// Checks a text that is saved into a bounded column: a column of a key, a unique key, a reference or an index, or one with a
    /// declared length (<see cref="SqlServerIndexSizes"/>). A text longer than the column is refused: the driver would cut a parameter value to the
    /// declared size without a word. In a column that is compared as a key, a text that ends in a space is refused: SQL Server's comparison ignores trailing spaces, so
    /// <c>'A '</c> would collide with <c>'A'</c> in the unique index and match it in a reference.
    /// </summary>
    /// <exception cref="SpoValueException">The text is too long (<c>SPO1077</c>) or ends in a space (<c>SPO1105</c>).</exception>
    public static string Checked(string value, string table, SchemaColumn column, int textLength)
    {
        if (textLength == 0)
            return value;
        if (value.Length > Math.Abs(textLength))
            throw SpoValueException.TextTooLong(table, column.Name, Math.Abs(textLength));
        // Only where the column is compared as a key (a positive length, see TextLength).
        if (textLength > 0 && value.Length > 0 && value[^1] == ' ')
            throw SpoValueException.TextTrailingSpace(table, column.Name);
        return value;
    }

    /// <summary>
    /// The trailing-space check of <see cref="Checked"/> for a text written to a mapped column. The physical width is checked by the
    /// writer already; a key, a unique key or a reference (a positive <paramref name="textLength"/>) refuses <c>'A '</c> as it does on a column of the model.
    /// </summary>
    public static object CheckedExisting(object stored, string table, SchemaColumn column, int textLength) =>
        textLength > 0 && stored is string { Length: > 0 } text && text[^1] == ' ' ? throw SpoValueException.TextTrailingSpace(table, column.Name) : stored;
}
