using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>Makes the identifiers of raw SQL (D-136, card P1.F21.1; experimental, D-64).</summary>
public static class SpoSql
{
    /// <summary>The longest name <see cref="Identifier"/> accepts.</summary>
    public const int MaxIdentifierLength = 128;

    /// <summary>A name written by the application: ASCII letters, digits and underscore, not starting with a digit. The provider quotes it.</summary>
    /// <param name="name">The table or column name.</param>
    /// <returns>The identifier.</returns>
    /// <exception cref="ArgumentException">The name is empty, too long or has any other character.</exception>
    public static SpoSqlIdentifier Identifier(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > MaxIdentifierLength || !(IsLetter(name[0]) || name[0] == '_'))
            throw new ArgumentException(AbstractionsMessages.SqlIdentifierInvalid, nameof(name));
        foreach (var ch in name.AsSpan(1))
            if (!(IsLetter(ch) || char.IsAsciiDigit(ch) || ch == '_'))
                throw new ArgumentException(AbstractionsMessages.SqlIdentifierInvalid, nameof(name));
        return new SpoSqlIdentifier(SpoSqlIdentifierKind.Name, name, null, null);
    }

    /// <summary>The table of the model class <typeparamref name="T"/>, with the model's prefix, as the model really names it.</summary>
    /// <typeparam name="T">A class of the model.</typeparam>
    /// <returns>The identifier; a class outside the model is an error when the statement runs.</returns>
    public static SpoSqlIdentifier Table<T>() => new(SpoSqlIdentifierKind.Table, null, typeof(T), null);

    /// <summary>The column of a property of the model class <typeparamref name="T"/>, as the model really names it.</summary>
    /// <typeparam name="T">A class of the model.</typeparam>
    /// <param name="property">The property, for example <c>x =&gt; x.Name</c>.</param>
    /// <returns>The identifier.</returns>
    public static SpoSqlIdentifier Column<T>(Expression<Func<T, object?>> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        var body = property.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } u)
            body = u.Operand;
        if (body is not MemberExpression { Member.Name: var name } member || member.Expression != property.Parameters[0])
            throw new ArgumentException(AbstractionsMessages.SqlIdentifierInvalid, nameof(property));
        return new SpoSqlIdentifier(SpoSqlIdentifierKind.Column, null, typeof(T), name);
    }

    /// <summary>
    /// Marks a value of a raw SQL statement as one that may be shown where the data layer logs parameter values (<c>LogParameterValues</c>).
    /// Without it every value of a raw statement shows as <c>&lt;redacted&gt;</c> (card P1.F23.4, D-190).
    /// </summary>
    /// <param name="value">The value, or a list of values, of one hole or <c>@name</c> parameter. It is sent as a parameter, as without this call.</param>
    /// <returns>The marked value, for a raw statement only.</returns>
    /// <remarks>
    /// <b>You take the responsibility:</b> FrankenSPO knows nothing about a raw value, so never mark personal data, a password, a token or a key.
    /// A binary value stays redacted and a long text is still cut. Experimental (D-64).
    /// </remarks>
    public static SpoLoggableValue Loggable(object? value) => new(value);

    private static bool IsLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
}
