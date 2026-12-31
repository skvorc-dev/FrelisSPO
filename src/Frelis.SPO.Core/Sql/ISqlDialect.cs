using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>Everything that differs between SQL databases, so that statements are built once and a provider only supplies its dialect (D-60).</summary>
/// <remarks>
/// A dialect renders text fragments and never executes anything. Every fragment is built from validated identifiers and parameter markers:
/// a dialect has no way to receive a value. Internal until a second provider uses the seam.
/// </remarks>
internal interface ISqlDialect : ISpoSchemaDialect
{
    /// <summary>The longest table or column name, in characters (the provider's <c>MaxIdentifierLength</c>).</summary>
    int MaxIdentifierLength { get; }

    /// <summary>The most parameters one command can carry (the provider's <c>MaxParameters</c>).</summary>
    int MaxParameters { get; }

    /// <summary>
    /// The most rows of one multi-row insert when the layer sets no <c>BatchSize</c> (card P1.F6.9). A database in the process (SQLite) has no round trip
    /// to save, and a prepared single-row statement is as fast and allocates less, so it takes 1; a server takes 100.
    /// </summary>
    int DefaultBatchSize => 100;

    /// <summary>How the database compares two names: schema checks match tables and columns with it.</summary>
    StringComparer NameComparer { get; }

    /// <summary>The name as the database stores it, for example lower case where unquoted names are folded; equal folded names are the same name.</summary>
    string FoldName(string name);

    /// <summary>Validates <paramref name="identifier"/> against <see cref="MaxIdentifierLength"/> and quotes it.</summary>
    string QuoteIdentifier(string identifier);

    /// <summary>A column qualified with a table alias, for example <c>"o"."Id"</c>; both names are validated and quoted.</summary>
    string QualifiedColumn(string alias, string column);

    /// <summary>A table with an alias for the FROM clause, for example <c>"Orders" AS "o"</c>; both names are validated and quoted.</summary>
    string AliasedTable(string table, string alias);

    /// <summary>
    /// The predicate "the key columns equal one of the keys": <paramref name="columns"/> are already quoted (and qualified), each row of
    /// <paramref name="markerRows"/> holds the parameter markers of one key in column order. At least one key is given.
    /// </summary>
    string KeyInList(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> markerRows);

    /// <summary>The marker of the parameter with the zero-based <paramref name="index"/> in a statement, for example <c>$p0</c> or <c>$1</c>.</summary>
    string ParameterMarker(int index);

    /// <summary>The SQL literal for a boolean constant.</summary>
    string BooleanLiteral(bool value);

    /// <summary>
    /// A value in its stored form (what the value converter gives for <paramref name="column"/>) as a SQL literal (card P1.F19.2): the one
    /// place a constant becomes SQL text. It renders the type values of a hierarchy's type column (D-84, card P1.F2b.5) and every constant
    /// of a view definition, which cannot have parameters. Never given text or a value from outside the compiled model.
    /// </summary>
    /// <remarks>
    /// Strings keep every character as data (quotes doubled, no comment mark or semicolon is special inside the quotes); a text with a NUL
    /// character or an unpaired surrogate, a number that is not finite, or a time finer than the column holds is refused (SPO1013, naming
    /// the column), never rounded or cut. A form the dialect cannot write is an error, never text.
    /// </remarks>
    string Literal(SchemaColumn column, object? stored);

    /// <summary>The statement that creates the view <paramref name="name"/> as <paramref name="select"/> (card P1.F19.2); there is no "create or replace".</summary>
    /// <param name="name">The view's name, validated by the dialect.</param>
    /// <param name="select">The rendered SELECT, which has no parameters.</param>
    string CreateView(string name, string select);

    /// <summary>The statement that drops the view <paramref name="name"/> (card P1.F19.2).</summary>
    /// <param name="name">The view's name, validated by the dialect.</param>
    string DropView(string name);

    /// <summary>
    /// The combined key of a grouped view (card P1.F19.2, <c>SpoViewKey.Of</c>) as one text: the canonical text of each part with a
    /// backslash and the separator <c>|</c> escaped by a backslash and a NULL part written <c>\N</c>, joined by <c>|</c>, so two
    /// different part lists never give the same text.
    /// </summary>
    /// <param name="parts">The quoted expression of each part and its column, at least two.</param>
    string ViewKey(IReadOnlyList<(string Expression, SchemaColumn Column)> parts);

    /// <summary>Equality where NULL equals NULL (C# semantics, D-46), for example <c>a IS b</c> or <c>a IS NOT DISTINCT FROM b</c>.</summary>
    string NullSafeEquals(string left, string right);

    /// <summary>The negation of <see cref="NullSafeEquals(string, string)"/>, including when exactly one side is NULL.</summary>
    string NullSafeNotEquals(string left, string right);

    /// <summary>Binary arithmetic (<c>+</c>, <c>-</c>, <c>*</c>) over two already-rendered SQL value expressions (card P1.F5e.2b).</summary>
    string Arithmetic(SpoArithmeticOperator op, string left, string right) => op switch
    {
        SpoArithmeticOperator.Add => $"({left} + {right})",
        SpoArithmeticOperator.Subtract => $"({left} - {right})",
        SpoArithmeticOperator.Multiply => $"({left} * {right})",
        SpoArithmeticOperator.Divide => $"({left} / {right})",
        SpoArithmeticOperator.Remainder => $"({left} % {right})",
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };

    /// <summary>Whether the two stored operands have an exact arithmetic representation for this operator.</summary>
    bool SupportsArithmetic(SpoArithmeticOperator op, SchemaColumn left, SchemaColumn right) =>
        op != SpoArithmeticOperator.Remainder || (left.StorageType != SpoStorageType.Double && right.StorageType != SpoStorageType.Double);

    /// <summary>
    /// The value of a bulk assignment that holds arithmetic, so that the statement fails when a step or the result does not fit
    /// <paramref name="target"/> (#557). <paramref name="steps"/> are the rendered operations, each a part of <paramref name="value"/>.
    /// A server fails such a statement itself, so by default the value stays as it is.
    /// </summary>
    string CheckedBulkValue(string value, IReadOnlyList<string> steps, SpoStorageType target) => value;

    /// <summary>
    /// A condition that is true when the integer calculation <paramref name="step"/> of a query left 64 bits (#557), or <c>null</c> where the
    /// database fails such a statement itself. <paramref name="operands"/> are the rendered integer values it starts from.
    /// </summary>
    string? OverflowTest(string step, IReadOnlyList<string> operands) => null;

    /// <summary><paramref name="value"/>, failing the statement when one of the <see cref="OverflowTest"/> conditions holds.</summary>
    string CheckedValue(string value, IReadOnlyList<string> tests) => value;

    /// <summary>
    /// Whether <c>SpoDecimalFormat.ScaledInteger</c> is what the database stores: a decimal is then an integer scaled by its column's
    /// scale, and calculations bring the scales together. Elsewhere the database keeps and computes its own decimals.
    /// </summary>
    bool StoresScaledDecimals => false;

    /// <summary>Whether a parameter can hold <see cref="double.NaN"/>; where it cannot, a query or bulk statement with one is refused.</summary>
    bool StoresNaN => true;

    /// <summary>
    /// Whether the database gives NULL where a <see cref="double"/> calculation or sum is not a number (#557), so that the statement has to
    /// tell such a NULL from a missing value.
    /// </summary>
    bool NaNIsNull => false;

    /// <summary>
    /// A condition that is true when the <see cref="double"/> calculation <paramref name="step"/> is NULL although none of
    /// <paramref name="operands"/> is, or <c>null</c> where the database computes NaN itself. With <paramref name="divide"/> a zero second
    /// operand keeps its NULL.
    /// </summary>
    string? NaNTest(string step, IReadOnlyList<string> operands, bool divide) => null;

    /// <summary>Unary negation (<c>-</c>) of an already-rendered SQL value expression (card P1.F5e.2b).</summary>
    string Negate(string operand) => $"(-({operand}))";

    /// <summary>Whether the provider implements the portable scalar alias operations.</summary>
    bool SupportsWiderScalarAliases => false;

    /// <summary>Concatenates text and treats null as empty, as C# does.</summary>
    string ConcatText(string left, string right) => $"(COALESCE({left}, '') || COALESCE({right}, ''))";

    /// <summary>Renders a built-in scalar function over an already-rendered operand and optional trim-set parameter.</summary>
    string ScalarFunction(SpoScalarFunction function, string operand, SchemaColumn column, string? trimCharacters) =>
        throw Query.SpoQueryNotSupportedException.ForOperator(function.ToString());

    /// <summary>Conditional expression (<c>CASE WHEN condition THEN whenTrue ELSE whenFalse END</c>, card P1.F5e.2b).</summary>
    string Conditional(string condition, string whenTrue, string whenFalse) =>
        $"(CASE WHEN {condition} THEN {whenTrue} ELSE {whenFalse} END)";

    /// <summary>Null-coalescing expression (<c>COALESCE(left, right)</c>, card P1.F5e.2b).</summary>
    string Coalesce(string left, string right) => $"COALESCE({left}, {right})";

    /// <summary>Ordinal, case-sensitive, wildcard-free string matching that is false for a NULL column (D-45).</summary>
    /// <param name="column">The quoted column.</param>
    /// <param name="text">The marker of the parameter that holds the text to find.</param>
    string StringMatch(SpoStringMatchKind kind, string column, string text);

    /// <summary><see cref="StringMatch(SpoStringMatchKind, string, string)"/> with the column's schema, so a dialect keeps the match ordinal
    /// on a column with a culture collation (D-154, card P1.F18.20).</summary>
    string StringMatch(SpoStringMatchKind kind, string column, string text, SchemaColumn schema) => StringMatch(kind, column, text);

    /// <summary>
    /// The condition of <c>SpoListHeaderPredicate</c>, ordinal and two-valued: the column starts with <paramref name="prefix"/> and either holds no
    /// <paramref name="end"/> or the comma-separated list between the two has one of <paramref name="items"/>.
    /// </summary>
    /// <param name="column">The quoted column.</param>
    /// <param name="prefix">A parameter marker.</param>
    /// <param name="end">A parameter marker.</param>
    /// <param name="items">The marker of a JSON array containing the items.</param>
    string ListHeaderHas(string column, string prefix, string end, string items);

    /// <summary>
    /// A condition that the text column <paramref name="column"/> equals one of <paramref name="literals"/> by ordinal comparison: case and
    /// length count, whatever collation the column has (an existing table may declare a case-insensitive one).
    /// </summary>
    /// <param name="column">The quoted column.</param>
    /// <param name="literals">The dialect's escaped text literals, at least one.</param>
    string OrdinalTextIn(string column, IReadOnlyList<string> literals) => $"{column} IN ({string.Join(", ", literals)})";

    /// <summary>Wraps a SELECT so it can be used in FROM, including an alias where the database needs one.</summary>
    string DerivedTable(string select);

    /// <summary>One ORDER BY key with NULL ordering rendered explicitly: NULL first ascending and last descending (D-61).</summary>
    string OrderingKey(string column, SchemaColumn schema, bool descending);

    /// <summary>
    /// <see cref="OrderingKey(string, SchemaColumn, bool)"/> in the FrankenSPO collation <paramref name="collation"/> (D-154, card P1.F18.12),
    /// for example <c>"Name" COLLATE "spo_hr_hr" ASC NULLS FIRST</c>. A dialect without FrankenSPO collations refuses it (the default), so the
    /// order is never the database's default in its place.
    /// </summary>
    /// <param name="column">The quoted (and qualified) column.</param>
    /// <param name="schema">The column.</param>
    /// <param name="descending">True for descending order.</param>
    /// <param name="collation">The SQL name of the collation, as <see cref="SpoOrdering.Collation"/> holds it; a dialect validates it.</param>
    string OrderingKey(string column, SchemaColumn schema, bool descending, string collation) =>
        throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.OrderingCollationNotSupported,
            Resources.CoreMessages.QueryCollationNotSupported(schema.Name, Text.TextCollation.TryResolveSqlName(collation, invariantGlobalization: false) is null ? "?" : collation));

    /// <summary>
    /// What <c>ORDER BY</c> sorts <paramref name="column"/> by, without the direction (card P1.F18.4): the column itself, or the column in the
    /// collation the order uses, so a keyset comparison <c>operand &gt; @p</c> agrees with the order exactly. <paramref name="collation"/> is
    /// <see cref="SpoOrdering.Collation"/>, validated like <see cref="OrderingKey(string, SchemaColumn, bool, string)"/>.
    /// </summary>
    string OrderingOperand(string column, SchemaColumn schema, string? collation) =>
        collation is null ? column : throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.OrderingCollationNotSupported,
            Resources.CoreMessages.QueryCollationNotSupported(schema.Name, collation));

    /// <summary>Whether <c>(a, b) &gt; (@1, @2)</c> compares row values left to right, as the dialect's own ordering does (card P1.F18.4); false by default.</summary>
    bool SupportsRowValueComparison => false;

    /// <summary>The expression passed to AVG() for <paramref name="column"/>; databases that need a cast (e.g. PostgreSQL integer to double precision) wrap it here.</summary>
    string AverageArgument(string column, SchemaColumn schema);

    /// <summary>The SUM of <paramref name="column"/> (already quoted and qualified), typed so the result reads back as the column's sum type: 64-bit integer, double or decimal.</summary>
    string SumExpression(string column, SchemaColumn schema) => $"SUM({column})";

    /// <summary>
    /// The count of <paramref name="argument"/> (<c>*</c> or a quoted column) in a group or next to a sum, typed so that it reads back
    /// as a 64-bit integer. A database whose <c>COUNT</c> is 32 bit uses its 64-bit form here.
    /// </summary>
    string CountExpression(string argument) => $"COUNT({argument})";

    /// <summary>Whether values of <paramref name="column"/> can be compared and ordered in SQL (D-46, D-61).</summary>
    bool IsComparable(SchemaColumn column);

    /// <summary>The paging clause, with a leading space, or an empty string when neither value is set. Values are added through <paramref name="addParameter"/>.</summary>
    string Paging(int? skip, int? take, Func<object, string> addParameter);

    /// <summary>The database's name for the storage type of <paramref name="column"/>, as the schema check compares it.</summary>
    string ColumnType(SchemaColumn column);

    /// <summary>A SELECT of the names of the user tables in the database, one column.</summary>
    string ListTables();

    /// <summary>
    /// A SELECT of the columns of the table named by the parameter <paramref name="tableMarker"/>, one row per column with: name (text), declared type (text),
    /// not-null (0/1), has-default (0/1) and 1-based position in the primary key (0 if none).
    /// </summary>
    string DescribeTable(string tableMarker);

    /// <summary>Maps a database exception to a typed constraint violation exception, or returns null if the exception is not a constraint violation (D-62).</summary>
    /// <param name="exception">The exception thrown by the database driver.</param>
    /// <param name="defaultTable">The table being operated on, used when the provider does not include the table name in the error.</param>
    /// <param name="entity">The entity CLR name being saved, if known.</param>
    /// <param name="primaryKey">The primary-key columns of the table being saved, if known: a provider whose error names only the constraint
    /// reports these columns when the constraint is the table's primary key (D-110).</param>
    SpoConstraintViolationException? MapConstraintViolation(Exception exception, string? defaultTable = null, string? entity = null, IReadOnlyList<string>? primaryKey = null);

    // The members below are the seam for a database that has no boolean expressions outside predicates, no row values, and its own
    // rules for names and text (card P1.F12.4). Each default renders exactly what the renderer rendered before the seam existed, so a
    // dialect that does not override them keeps its SQL text.

    /// <summary>A table name as a FROM, INSERT, UPDATE or DELETE target; a dialect with a configurable schema qualifies it.</summary>
    string QuoteTable(string table) => QuoteIdentifier(table);

    /// <summary>
    /// An ordering comparison of a nullable column with a parameter that is never NULL, as a two-valued predicate (D-46): false, not
    /// unknown, for a NULL column, so that NOT around it gives true as in C#.
    /// </summary>
    string TwoValuedComparison(string column, string comparison, string parameter) =>
        $"COALESCE({column} {comparison} {parameter}, {BooleanLiteral(false)})";

    /// <summary>
    /// An ordering comparison of two columns of which at least one is nullable, as a two-valued predicate (card P1.F18.1, D-46): false,
    /// not unknown, when either is NULL.
    /// </summary>
    string TwoValuedColumnComparison(string left, string comparison, string right) =>
        $"COALESCE({left} {comparison} {right}, {BooleanLiteral(false)})";

    /// <summary>Equality of two columns with C# null semantics (card P1.F18.1): true when both are NULL, never unknown.</summary>
    string ColumnEquals(string left, string right, SchemaColumn schema) => NullSafeEquals(left, right);

    /// <summary>Inequality of two columns with C# null semantics (card P1.F18.1): true when exactly one is NULL, never unknown.</summary>
    string ColumnNotEquals(string left, string right, SchemaColumn schema) => NullSafeNotEquals(left, right);

    /// <summary>Equality of a column with a parameter that is never NULL; <paramref name="schema"/> lets a dialect add what its text comparison needs.</summary>
    string NullSafeEquals(string left, string right, SchemaColumn schema) => NullSafeEquals(left, right);

    /// <summary>
    /// <see cref="NullSafeEquals(string, string, SchemaColumn)"/> for a bare column, in a form the database can answer from an index: true or
    /// false, never unknown, and false for a NULL column.
    /// </summary>
    string IndexableEquals(string column, string parameter, SchemaColumn schema) => NullSafeEquals(column, parameter, schema);

    /// <summary>Inequality of a column with a parameter that is never NULL; true for a NULL column, as in C#.</summary>
    string NullSafeNotEquals(string left, string right, SchemaColumn schema) => NullSafeNotEquals(left, right);

    /// <summary>The match of one key or version column with its parameter in the WHERE clause of a statement by key.</summary>
    // A selected physical type may need a comparable SQL expression; SELECT keeps the original stored value.
    string ComparableColumn(string column, SchemaColumn schema) => column;

    string KeyEquals(string column, string parameter, SchemaColumn schema) => $"{column} = {parameter}";

    /// <summary>
    /// The statement that takes numbers from one counter (D-87) and returns the first of them as its only value. It creates the
    /// counter row when the series has none, starting behind the highest number stored in the entity's table, or adds to it.
    /// Every part is a quoted identifier or a parameter marker made by the renderer.
    /// </summary>
    /// <remarks>
    /// The default is the form of SQLite and PostgreSQL. The <c>WHERE</c> is never empty: it always asks for a set number, which is
    /// the condition of the unique index of the number (so the <c>MAX</c> is one step in that index), and SQLite needs a
    /// <c>WHERE</c> between <c>SELECT</c> and <c>ON CONFLICT</c>.
    /// </remarks>
    string TakeNumbers(SqlNumberParts p) => p.Floor is null
        ? $"INSERT INTO {p.Counters} ({p.KeyColumns}, {p.NextValue}) " +
          $"SELECT {p.KeyValues}, COALESCE(MAX({p.Number}), 0) + 1 + {p.Count} FROM {p.Table} {p.Alias} WHERE {p.Where} " +
          $"ON CONFLICT ({p.KeyColumns}) DO UPDATE SET {p.NextValue} = {p.Counters}.{p.NextValue} + {p.Count} " +
          $"RETURNING {p.NextValue} - {p.Count}"
        // With a floor (supplied numbers, repair): the counter is first raised to it, and never lowered.
        : $"INSERT INTO {p.Counters} ({p.KeyColumns}, {p.NextValue}) " +
          $"SELECT {p.KeyValues}, {Greatest($"COALESCE(MAX({p.Number}), 0) + 1", p.Floor)} + {p.Count} FROM {p.Table} {p.Alias} WHERE {p.Where} " +
          $"ON CONFLICT ({p.KeyColumns}) DO UPDATE SET {p.NextValue} = {Greatest($"{p.Counters}.{p.NextValue}", p.Floor)} + {p.Count} " +
          $"RETURNING {p.NextValue} - {p.Count}";

    /// <summary>The greater of two integer expressions (D-87).</summary>
    string Greatest(string left, string right) => $"GREATEST({left}, {right})";

    /// <summary>
    /// The statement that sets a counter to exactly <see cref="SqlNumberParts.Floor"/> when the series is below it (D-87): no stored
    /// number of the series is at or above it, and the counter, when there is one, is below it. It returns the new counter, or no
    /// row when nothing changed. The condition on the counter is evaluated on the locked counter row, so a concurrent saver of
    /// the series is either seen or waits. <see cref="SqlNumberParts.Count"/> is not used.
    /// </summary>
    string SetNextNumber(SqlNumberParts p)
    {
        var reached = $"SELECT 1 FROM {p.Table} {p.Alias} WHERE {p.Where} AND {p.Number} >= {p.Floor}";
        return $"INSERT INTO {p.Counters} ({p.KeyColumns}, {p.NextValue}) " +
            $"SELECT {p.KeyValues}, {p.Floor} WHERE NOT EXISTS ({reached}) " +
            $"ON CONFLICT ({p.KeyColumns}) DO UPDATE SET {p.NextValue} = excluded.{p.NextValue} " +
            $"WHERE {p.Counters}.{p.NextValue} < excluded.{p.NextValue} AND NOT EXISTS ({reached}) " +
            $"RETURNING {p.NextValue}";
    }

    /// <summary><see cref="KeyInList(IReadOnlyList{string}, IReadOnlyList{IReadOnlyList{string}})"/> with the columns' schema.</summary>
    string KeyInList(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> markerRows, IReadOnlyList<SchemaColumn> schema) =>
        KeyInList(columns, markerRows);

    /// <summary>
    /// Whether a key list over one column is sent as one array parameter (<see cref="KeyInArray"/>) instead of one parameter per key
    /// (D-83, card P1.F5c.2). A list of any length is then one statement with one parameter, and the statement text does not change
    /// with the number of keys.
    /// </summary>
    bool KeyListsAreArrays => false;

    /// <summary>
    /// Whether a key list that is not an array is padded to a bucket of 1, 2, 4, 8, 16, 32, 64, then steps of 128 keys (card P1.F6.7), the
    /// unused slots repeating the last key. Statements of lists of 1 to 200 keys are then a few texts, not one per length, so the driver's
    /// prepared statements are reused. A padded slot repeats a real key, so the rows are the same, also under NOT.
    /// </summary>
    bool PadsKeyLists => false;

    /// <summary>
    /// Whether a key list over this one column is sent as one array parameter. A column of the model follows <see cref="KeyListsAreArrays"/>;
    /// a column mapped to an existing storage type does too where <see cref="KeyArrayOfExisting"/> can carry its values exactly.
    /// </summary>
    bool KeyListIsArray(SchemaColumn column) => KeyListsAreArrays && column.ExistingStorage is null;

    /// <summary>
    /// The array parameter of a key list over a column mapped to an existing storage type, from its stored values (at least one, none null,
    /// each as the dialect's value converter made it); only called when <see cref="KeyListIsArray"/> is true for the column. The elements are
    /// converted to one type that holds every value the column's own type does, so a value outside a narrow column's range matches no row and fails nothing.
    /// </summary>
    object KeyArrayOfExisting(SchemaColumn column, IReadOnlyList<object> stored) => throw new NotSupportedException();

    /// <summary>
    /// The predicate "the column equals one of the elements of the array parameter"; only called when <see cref="KeyListsAreArrays"/>.
    /// <paramref name="column"/> is already quoted (and qualified), <paramref name="marker"/> is the marker of the array parameter.
    /// </summary>
    string KeyInArray(string column, string marker, SchemaColumn schema) => throw new NotSupportedException();

    /// <summary>
    /// A key list over one column too long for one parameter per value, as one parameter of JSON text (card P1.F5e.10b, D-191);
    /// <paramref name="stored"/> holds the stored values, at least one, none null. Null when this dialect cannot carry the column's values
    /// that way exactly; the list then stays one parameter per value and a statement over the parameter limit is refused (SPO1013).
    /// </summary>
    JsonKeyList? KeyInJson(SchemaColumn column, IReadOnlyList<object> stored) => null;

    /// <summary>
    /// The model's value of a <c>Guid</c> as this dialect hands it to the driver, for the parameter values a data layer logs (card P1.F23.4):
    /// the log shows what the application knows, never a provider's byte arrangement. The default is the value itself.
    /// </summary>
    Guid ModelGuid(Guid stored) => stored;

    /// <summary>The select list of a query whose rows are only counted; a dialect whose derived tables need column names gives it one.</summary>
    string CountedColumn => "1";

    /// <summary>The statement that returns whether <paramref name="select"/> has a row, as one value.</summary>
    string ExistsStatement(string select) => $"SELECT EXISTS({select})";

    /// <summary>
    /// <see cref="Paging(int?, int?, Func{object, string})"/> for a dialect that can only page an ordered query:
    /// <paramref name="ordered"/> tells whether an ORDER BY was rendered, and <paramref name="defaultOrder"/> gives the order to use otherwise.
    /// </summary>
    string Paging(int? skip, int? take, Func<object, string> addParameter, bool ordered, Func<string> defaultOrder) =>
        Paging(skip, take, addParameter);

    /// <summary>
    /// The clause that makes a bulk <c>UPDATE</c> or <c>DELETE</c> return the given columns of each row it changes (card P1.F22.3), with its
    /// leading space. By default a trailing <c>RETURNING</c>; see <see cref="BulkReturningBeforeWhere"/> for the dialect that names it earlier.
    /// </summary>
    /// <param name="quotedColumns">The quoted column names.</param>
    /// <param name="deleted">Whether the statement is a <c>DELETE</c> (the rows as they were) rather than an <c>UPDATE</c> (the rows as they are now).</param>
    string BulkReturning(IReadOnlyList<string> quotedColumns, bool deleted) => " RETURNING " + string.Join(", ", quotedColumns);

    /// <summary>The clause or trailing statement that returns the database-generated key from one insert.</summary>
    string InsertReturning(IReadOnlyList<SchemaColumn> generated) =>
        " RETURNING " + string.Join(", ", generated.Select(column => QuoteIdentifier(column.Name)));

    /// <summary>Whether <see cref="BulkReturning"/> stands in front of the <c>WHERE</c> clause (SQL Server's <c>OUTPUT</c>) instead of behind it.</summary>
    bool BulkReturningBeforeWhere => false;

    /// <summary>The statement that creates a savepoint (D-86). The name is generated from two numbers (<see cref="Frelis.SPO.Abstractions.Providers.SpoSavepoint.Name"/>), never taken from input.</summary>
    string CreateSavepoint(Frelis.SPO.Abstractions.Providers.SpoSavepoint savepoint) => "SAVEPOINT " + savepoint.Name;

    /// <summary>The statement that ends a savepoint and keeps its work; null for a database that has no such statement.</summary>
    string? ReleaseSavepoint(Frelis.SPO.Abstractions.Providers.SpoSavepoint savepoint) => "RELEASE SAVEPOINT " + savepoint.Name;

    /// <summary>The statement that discards the work since a savepoint; the savepoint itself still exists afterwards where the database has a release statement.</summary>
    string RollbackToSavepoint(Frelis.SPO.Abstractions.Providers.SpoSavepoint savepoint) => "ROLLBACK TO SAVEPOINT " + savepoint.Name;

    /// <summary>
    /// The table hint of a locked read of one row, placed behind the table name with its leading space (D-86); empty for a dialect
    /// that locks with a clause at the end of the statement, or that has no row locks.
    /// </summary>
    string LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, bool noWait) => string.Empty;

    /// <summary>
    /// The clause of a locked read of one row, placed at the end of the statement with its leading space; empty for a dialect that
    /// locks with a table hint, or that has no row locks.
    /// </summary>
    string LockClause(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, bool noWait) => string.Empty;

    /// <summary>
    /// The row-lock clause of a read that joins several tables (card P1.F2b.6), which locks the rows of the table under
    /// <paramref name="alias"/> only; the joined tables may be on the nullable side of an outer join. By default the plain clause.
    /// </summary>
    string LockClauseOf(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode mode, bool noWait, string alias) => LockClause(mode, noWait);

    /// <summary>
    /// The statement that bounds the lock wait of the statements behind it: whole milliseconds rendered as an invariant integer,
    /// never text from outside. Null for a database without such a setting.
    /// </summary>
    string? LockWaitStatement(long milliseconds) => null;

    /// <summary>
    /// The typed lock error for a provider exception (D-86): a lock wait that ran out, a deadlock, a serialization failure
    /// (each a <see cref="Frelis.SPO.Abstractions.Exceptions.SpoTransientLockException"/>), or a conflict with a lock of the same
    /// connection; null for any other exception. The provider exception becomes the inner exception; nothing of its text is copied.
    /// </summary>
    Exception? MapLockError(Exception exception) => null;

    /// <summary>
    /// Whether the exception is an error of one row's data that no constraint names (a value out of range, a conversion that failed, a text
    /// that does not fit): after a failed batch (card P1.F6.10) such an error is found again by running the rows one by one. A lost connection,
    /// a deadlock or any other error is not, and false is the safe answer: the error is raised as it is and nothing is re-run.
    /// </summary>
    bool IsRowDataError(Exception exception) => false;

    /// <summary>
    /// The typed transient error (<see cref="Frelis.SPO.Abstractions.Exceptions.SpoTransientException"/>) for a provider exception
    /// that indicates a transient cloud or connection failure rather than a lock error or bad request; null for any other exception.
    /// </summary>
    Exception? MapTransientError(Exception exception) => null;

    /// <summary>
    /// Maps a database value error that is not a constraint violation (such as string or binary truncation, SQL Server 8152 and
    /// 2628) to a typed <see cref="Frelis.SPO.Core.Data.SpoValueException"/> with a generic message that never exposes the value;
    /// null for any other exception.
    /// </summary>
    Exception? MapValueError(Exception exception, string? defaultTable = null) => null;
}

/// <summary>The parts of a counter statement (<see cref="ISqlDialect.TakeNumbers"/>): quoted names and parameter markers only.</summary>
/// <param name="Counters">The counter table.</param>
/// <param name="EntityId">The counter's entity id column.</param>
/// <param name="FieldNumber">The counter's field number column.</param>
/// <param name="Key">The counter's series key column.</param>
/// <param name="NextValue">The counter's next-number column.</param>
/// <param name="EntityIdValue">The marker of the entity id.</param>
/// <param name="FieldNumberValue">The marker of the field number.</param>
/// <param name="KeyValue">The marker of the series key.</param>
/// <param name="Count">The marker of how many numbers are taken.</param>
/// <param name="Table">The entity's table.</param>
/// <param name="Alias">The alias of the entity's table in the statement.</param>
/// <param name="Number">The number column, qualified with <paramref name="Alias"/>.</param>
/// <param name="Where">The rows of the series that have a number: the series columns equal their markers, and the number is set.</param>
/// <param name="Floor">The marker of the number the counter is raised to at least, or set to; null for a plain take.</param>
/// <param name="Tenant">In tenant mode (D-88, card P1.F10.4b) the counter's tenant column, which leads its key; null without tenant mode.</param>
/// <param name="TenantValue">The marker of the tenant; null without tenant mode.</param>
/// <param name="Company">In company mode (D-157, card P1.F10.5a-3) the counter's company column, which follows the tenant column in its key; null without company mode.</param>
/// <param name="CompanyValue">The marker of the company; null without company mode.</param>
internal sealed record SqlNumberParts(string Counters, string EntityId, string FieldNumber, string Key, string NextValue,
    string EntityIdValue, string FieldNumberValue, string KeyValue, string Count, string Table, string Alias, string Number, string Where, string? Floor = null,
    string? Tenant = null, string? TenantValue = null, string? Company = null, string? CompanyValue = null)
{
    /// <summary>The key columns of the counter, comma separated: the tenant's, then the company's, first when there are any.</summary>
    public string KeyColumns => (Tenant is null ? string.Empty : Tenant + ", ") + (Company is null ? string.Empty : Company + ", ") + $"{EntityId}, {FieldNumber}, {Key}";

    /// <summary>The markers of <see cref="KeyColumns"/>, in the same order.</summary>
    public string KeyValues => (TenantValue is null ? string.Empty : TenantValue + ", ") + (CompanyValue is null ? string.Empty : CompanyValue + ", ") + $"{EntityIdValue}, {FieldNumberValue}, {KeyValue}";
}
