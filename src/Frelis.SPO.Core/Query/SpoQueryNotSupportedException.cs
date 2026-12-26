using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>Thrown when a query uses something outside the supported subset, or a column that cannot be compared exactly.</summary>
/// <remarks>The message names the operator or member only, never SQL text or values (D-32, D-46).</remarks>
public sealed class SpoQueryNotSupportedException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1013";

    private SpoQueryNotSupportedException(string operatorName, string message) : base(message) => Operator = operatorName;

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The operator, method or member that is not supported.</summary>
    public string Operator { get; }

    /// <summary>Creates a localized refusal for an operator the provider cannot translate exactly.</summary>
    /// <param name="operatorName">The logical operator or member name, without SQL or operand values.</param>
    public static SpoQueryNotSupportedException ForOperator(string operatorName) =>
        new(operatorName, CoreMessages.QueryNotSupported(operatorName)) { Unsupported = true };

    /// <summary>
    /// The refusal of a saved form (<c>SpoFilter.FromLambda</c>, <c>ToJson</c>) of what <see cref="Unsupported"/> marks: a query may accept
    /// what a filter cannot hold, so the message says so instead of saying that the query cannot use it (#557).
    /// </summary>
    internal static SpoQueryNotSupportedException ForSavedFilter(string operatorName) =>
        new(operatorName, CoreMessages.QuerySavedFilterNotSupported(operatorName));

    /// <summary>Whether this refuses an operator or column as outside the subset, so that <see cref="ForSavedFilter"/> can reword it.</summary>
    internal bool Unsupported { get; private init; }

    internal static SpoQueryNotSupportedException ForNaN() => new("NaN", CoreMessages.QueryNaN());

    internal static SpoQueryNotSupportedException ForInfinityInJson() => new("infinity", CoreMessages.QueryNotFiniteInJson());

    internal static SpoQueryNotSupportedException ForColumn(string column, string typeName) =>
        new($"{column} ({typeName})", CoreMessages.QueryColumnNotSupported(column, typeName)) { Unsupported = true };

    /// <summary>
    /// <see cref="ForColumn(string, string)"/> raised by a server for a remote query (card P1.F26.23): it also names the class and field of the
    /// column, which the middle tier sends instead of the name, so the client rebuilds the same message from its own model.
    /// </summary>
    internal static SpoQueryNotSupportedException ForColumn(string column, string typeName, Guid entity, int field) =>
        new($"{column} ({typeName})", CoreMessages.QueryColumnNotSupported(column, typeName)) { Entity = entity, Field = field };

    /// <summary>The entity id of the class whose column was refused, where a server names it for the wire; null otherwise.</summary>
    internal Guid? Entity { get; private init; }

    /// <summary>The field number of the refused column, with <see cref="Entity"/>; null otherwise.</summary>
    internal int? Field { get; private init; }

    /// <summary>A call that is about soft delete (<c>Restore</c>, <c>Purge</c>) on a class that keeps none; the message names the call and the class.</summary>
    internal static SpoQueryNotSupportedException ForNoSoftDelete(string call, string entity) =>
        new(call, CoreMessages.QueryNoSoftDelete(call, entity));

    /// <summary>
    /// A query that compares, sorts, groups, sums, filters or projects a protected field (D-93, card P1.F16.4): its value is ciphertext in the database
    /// and is never evaluated there or in memory. Names the property only.
    /// </summary>
    internal static SpoQueryNotSupportedException ForProtected(string property) =>
        new(property, CoreMessages.QueryProtectedField(property));

    internal static SpoQueryNotSupportedException ForValue(string column) =>
        new(column, CoreMessages.QueryValueNotExact(column));

    /// <summary>A set statement that puts an expression which can be <c>null</c> into a property that takes none (#557). Names the column.</summary>
    internal static SpoQueryNotSupportedException ForNullableValue(string column) =>
        new(column, CoreMessages.QuerySetMayBeNull(column));

    /// <summary>A decimal constant with more digits than the column's <c>[SpoPrecision]</c> allows (D-67). Names the column, never the value.</summary>
    internal static SpoQueryNotSupportedException ForDecimalSize(string column) =>
        new(column, CoreMessages.QueryDecimalNotExact(column));

    /// <summary>A constant that has no exact SQL text for its column (card P1.F19.2): a non-finite number, a text with NUL or a lone surrogate, a value finer than the column holds. Names the column, never the value.</summary>
    internal static SpoQueryNotSupportedException ForLiteral(string column) =>
        new(column, CoreMessages.QueryLiteralNotExact(column));

    /// <summary>A filter field whose stored form does not compare exactly on this provider (card P1.F10.6a); the message names the field, type and provider.</summary>
    internal static SpoQueryNotSupportedException ForProvider(string field, string typeName, string provider) =>
        new($"{field} ({typeName})", CoreMessages.FilterColumnNotOnProvider(field, typeName, provider)) { FilterField = field };

    /// <summary>The filter field of <see cref="ForProvider"/>, by which a server finds the class and field of the column (card P1.F26.24b); null otherwise.</summary>
    internal string? FilterField { get; private init; }

    /// <summary>A filter that compares a field with a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Unspecified"/> (card P1.F10.6a).</summary>
    internal static SpoQueryNotSupportedException ForUnspecifiedTime(string field) =>
        new(field, CoreMessages.FilterTimeUnspecified(field));

    /// <summary>
    /// A query that reads through a reference path whose join cannot carry the target's read restriction (card P1.F18.10): a class of a
    /// hierarchy, or a filter that is not a plain condition on the target's columns. Fail closed, so a hidden row can never be probed
    /// through the path. Names the path.
    /// </summary>
    internal static SpoQueryNotSupportedException ForFilteredPath(string path) =>
        new(path, CoreMessages.QueryPathFiltered(path));

    /// <summary>A query that reads a complex value type, or one of its members (card P1.F2b.12): refused until queries on value types are supported, so no wrong SQL runs and nothing is evaluated on the client.</summary>
    internal static SpoQueryNotSupportedException ForValueType(string member) =>
        new(member, CoreMessages.QueryValueTypeNotSupported(member));

    /// <summary>A statement that needs more parameters than the provider's command can carry (card P1.F18.10); names the limit, never a value.</summary>
    internal static SpoQueryNotSupportedException ForTooManyParameters(int limit) =>
        new("parameters", CoreMessages.QueryTooManyParameters(limit));

    /// <summary>A filter evaluated in memory that reads a field through a reference that is not loaded (card P1.F18.2): never loaded, never guessed.</summary>
    internal static SpoQueryNotSupportedException ForUnloadedReference(string field) =>
        new(field, CoreMessages.FilterReferenceNotLoaded(field));
}
