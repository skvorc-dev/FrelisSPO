using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Data;

/// <summary>Thrown when a value cannot be stored or read exactly by the provider; nothing has been written.</summary>
/// <remarks>The same type and codes for every provider (D-42, D-61). The message names table and column only, never the value.</remarks>
public sealed class SpoValueException : Exception
{
    /// <summary>A <c>DateTime</c> that is not UTC was passed for saving.</summary>
    public const string DateTimeNotUtcCode = "SPO1007";

    /// <summary>A <c>DateTimeOffset</c> with a non-zero offset or sub-microsecond ticks was passed for saving.</summary>
    public const string DateTimeOffsetNotRepresentableCode = "SPO1018";

    /// <summary>A <c>DateTime</c> with sub-microsecond ticks cannot be stored exactly.</summary>
    public const string DateTimeNotRepresentableCode = "SPO1022";

    /// <summary>An enum value, or a stored enum name, matches no member.</summary>
    public const string EnumValueUnknownCode = "SPO1019";

    /// <summary>A text value contains the NUL character, which the provider cannot store.</summary>
    public const string TextContainsNulCode = "SPO1026";

    /// <summary>A stored value is not valid for its column type (for example a malformed <c>DateOnly</c> text); the read stops (D-65).</summary>
    public const string StoredValueInvalidCode = "SPO1036";

    /// <summary>A <c>TimeOnly</c> with sub-microsecond ticks cannot be stored exactly in a PostgreSQL <c>time</c> column (D-65).</summary>
    public const string TimeOnlyNotRepresentableCode = "SPO1037";

    /// <summary>A <c>decimal</c> has more fraction or integer digits than its <c>[SpoPrecision]</c> allows (D-67).</summary>
    public const string DecimalNotRepresentableCode = "SPO1039";

    /// <summary>A typed getter for a value that cannot be null read a NULL column; the column holds NULL although the property is not nullable (D-107).</summary>
    public const string NullInNotNullCode = "SPO1075";

    /// <summary>
    /// A text value is longer than its column allows: the length declared with <c>[SpoMaxLength]</c> (counted as <see cref="string.Length"/>),
    /// 250 characters for the "by" columns, or the bounded length of a key or indexed column on SQL Server; nothing was written.
    /// </summary>
    public const string TextTooLongCode = "SPO1077";

    /// <summary>
    /// A text value for a key, unique or reference column ends in a space on a database whose comparison ignores trailing spaces
    /// (SQL Server): it could not be told from the value without them; nothing was written.
    /// </summary>
    public const string TextTrailingSpaceCode = "SPO1105";

    /// <summary>
    /// A text to match (<c>StartsWith</c>, <c>EndsWith</c>, <c>Contains</c>, or <c>startswith</c>, <c>endswith</c>, <c>contains</c> of a
    /// dynamic filter) is longer than the provider can match: 1 998 characters on SQL Server, whose <c>LIKE</c> pattern holds at most 8 000
    /// bytes. Raised before any SQL is sent. The message names the table, the column and the limit, never the value.
    /// </summary>
    public const string MatchTextTooLongCode = "SPO1231";

    /// <summary>A key value is longer than the database can index (PostgreSQL: about 2700 bytes per index entry); nothing was written.</summary>
    public const string KeyTooLongCode = "SPO1084";

    /// <summary>
    /// The values of the series fields of a sequential property make a series key longer than the counter table takes (440
    /// characters); nothing was written. The message names the table and the column of the number, never a value.
    /// </summary>
    public const string SeriesKeyTooLongCode = "SPO1123";

    /// <summary>
    /// A property of a derived class that cannot be null is null on save, and its column in a parent table is nullable because the rows of
    /// the other classes of that table have no value for it (D-84, card P1.F2b.4); nothing was written. The message names the class, the
    /// property, the table and the column, never a value.
    /// </summary>
    public const string RequiredValueNullCode = "SPO1187";

    /// <summary>A text value is longer than its column allows (<c>SPO1261</c>); nothing was written.</summary>
    public const string ValueTooLongCode = "SPO1261";

    internal const string ProviderValueOutOfRangeCode = "SPO1262";

    /// <summary>
    /// A text value of a protected property is not valid Unicode (a surrogate without its pair), so it has no exact UTF-8 form to encrypt
    /// (card P1.F16.2a); nothing was written.
    /// </summary>
    public const string TextNotUnicodeCode = "SPO1317";

    /// <summary>A value does not fit the physical type of an existing column.</summary>
    public const string ValueOutsideColumnRangeCode = "SPO1506";

    private SpoValueException(string code, string message, string table, string column, Exception? innerException = null) : base(message, innerException)
    {
        Code = code;
        Table = table;
        Column = column;
    }

    /// <summary>The stable error code, the same in every language.</summary>
    public string Code { get; }

    /// <summary>The table of the column.</summary>
    public string Table { get; }

    /// <summary>The column that got the value.</summary>
    public string Column { get; }

    // Card P1.F26.42: the CLR name of the class whose value it is, where the thrower knows it. Several classes of a hierarchy can share one
    // table and column; the middle tier names this one. Never in the message.
    internal string? Entity { get; private set; }

    internal SpoValueException For(string clrName)
    {
        Entity ??= clrName;
        return this;
    }

    internal static SpoValueException DateTimeNotUtc(string table, string column) =>
        new(DateTimeNotUtcCode, CoreMessages.DateTimeNotUtc(table, column), table, column);

    internal static SpoValueException DateTimeOffsetNotRepresentable(string table, string column) =>
        new(DateTimeOffsetNotRepresentableCode, CoreMessages.DateTimeOffsetNotRepresentable(table, column), table, column);

    internal static SpoValueException DateTimeNotRepresentable(string table, string column) =>
        new(DateTimeNotRepresentableCode, CoreMessages.DateTimeNotRepresentable(table, column), table, column);

    internal static SpoValueException EnumValueUnknown(string table, string column) =>
        new(EnumValueUnknownCode, CoreMessages.EnumValueUnknown(table, column), table, column);

    internal static SpoValueException TextContainsNul(string table, string column) =>
        new(TextContainsNulCode, CoreMessages.TextContainsNul(table, column), table, column);

    /// <summary>Creates a localized error for a stored value that has no valid representation in its column type.</summary>
    /// <param name="table">The validated table name.</param>
    /// <param name="column">The validated column name.</param>
    public static SpoValueException StoredValueInvalid(string table, string column) =>
        new(StoredValueInvalidCode, CoreMessages.StoredValueInvalid(table, column), table, column);

    internal static SpoValueException ValueOutsideColumnRange(string table, string column) =>
        new(ValueOutsideColumnRangeCode, CoreMessages.ValueOutsideColumnRange(table, column), table, column);

    internal static SpoValueException TimeOnlyNotRepresentable(string table, string column) =>
        new(TimeOnlyNotRepresentableCode, CoreMessages.TimeOnlyNotRepresentable(table, column), table, column);

    internal static SpoValueException DecimalNotRepresentable(string table, string column) =>
        new(DecimalNotRepresentableCode, CoreMessages.DecimalNotRepresentable(table, column), table, column);

    internal static SpoValueException KeyTooLong(string table, string column) =>
        new(KeyTooLongCode, CoreMessages.KeyTooLong(table, column), table, column);

    internal static SpoValueException SeriesKeyTooLong(string table, string column, int maxLength) =>
        new(SeriesKeyTooLongCode, CoreMessages.SeriesKeyTooLong(table, column, maxLength), table, column);

    internal static SpoValueException TextTooLong(string table, string column, int maxLength) =>
        new(TextTooLongCode, CoreMessages.TextTooLong(table, column, maxLength), table, column);

    internal static SpoValueException ValueTooLong(string? table = null, string? column = null, Exception? innerException = null) =>
        new(ValueTooLongCode, CoreMessages.ValueTooLong, table ?? string.Empty, column ?? string.Empty, innerException);

    internal static SpoValueException ProviderValueOutOfRange(string? table, Exception innerException) =>
        new(ProviderValueOutOfRangeCode, CoreMessages.ProviderValueOutOfRange, table ?? string.Empty, string.Empty, innerException);

    // NaN on SQLite, NaN and the infinities on SQL Server: found before the value reaches the database.
    internal static SpoValueException NumberNotStorable(string table, string column) =>
        new(ProviderValueOutOfRangeCode, CoreMessages.ProviderValueOutOfRange, table, column);

    internal static SpoValueException MatchTextTooLong(string table, string column, int maxLength, string provider) =>
        new(MatchTextTooLongCode, CoreMessages.MatchTextTooLong(table, column, maxLength, provider), table, column);

    internal static SpoValueException TextTrailingSpace(string table, string column) =>
        new(TextTrailingSpaceCode, CoreMessages.TextTrailingSpace(table, column), table, column);

    internal static SpoValueException TextNotUnicode(string table, string column) =>
        new(TextNotUnicodeCode, CoreMessages.TextNotUnicode(table, column), table, column);

    internal static SpoValueException RequiredValueNull(string table, string column, string entity, string property) =>
        new(RequiredValueNullCode, CoreMessages.RequiredValueNull(table, column, entity, property), table, column);

    /// <summary>Creates a localized error for a stored NULL in a column a reader requires to be non-null.</summary>
    /// <param name="table">The validated table name.</param>
    /// <param name="column">The validated column name.</param>
    public static SpoValueException NullInNotNull(string table, string column) =>
        new(NullInNotNullCode, CoreMessages.NullInNotNull(table, column), table, column);

    /// <summary>Whether <paramref name="code"/> is one of the codes of this type.</summary>
    internal static bool IsCode(string code) => code is DateTimeNotUtcCode or DateTimeOffsetNotRepresentableCode or DateTimeNotRepresentableCode
        or EnumValueUnknownCode or TextContainsNulCode or StoredValueInvalidCode or TimeOnlyNotRepresentableCode or DecimalNotRepresentableCode
        or NullInNotNullCode or TextTooLongCode or TextTrailingSpaceCode or MatchTextTooLongCode or KeyTooLongCode or SeriesKeyTooLongCode
        or RequiredValueNullCode or ValueTooLongCode or ProviderValueOutOfRangeCode or TextNotUnicodeCode or ValueOutsideColumnRangeCode;

    /// <summary>
    /// The exception a middle-tier server sent by its code (card P1.F26.22): the server sends no value, table or column name, so
    /// <paramref name="table"/> and <paramref name="column"/> are the client's own names for the entity and field the server named, or empty.
    /// </summary>
    internal static SpoValueException FromServer(string code, string? table, string? column) =>
        table is { Length: > 0 } && column is { Length: > 0 }
            ? new(code, CoreMessages.ValueRefusedByServer(table, column, code), table, column)
            : new(code, CoreMessages.ValueRefusedByServerNoColumn(code), string.Empty, string.Empty);
}
