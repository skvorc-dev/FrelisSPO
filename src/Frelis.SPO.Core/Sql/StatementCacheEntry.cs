using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>One parameter of a cached statement: its name, its explicit provider type and the check its value must pass on every execution.</summary>
/// <param name="Name">The parameter's name.</param>
/// <param name="StorageType">The provider type the parameter is sent as, also when the value is null.</param>
/// <param name="IsNullable">Whether a null value is allowed.</param>
/// <param name="Check">Runs on every execution with the value (precision, declared size and scale, the UTC rule) and returns the value to send; null for no check.</param>
/// <param name="Field">The modeled field of the parameter, if it has one.</param>
internal sealed record StatementParameter(string Name, SpoStorageType StorageType, bool IsNullable, Func<object?, object?>? Check = null,
    ParameterField? Field = null);

/// <summary>
/// What the cache keeps for one shape (card P1.F6b.1): the SQL text, the parameter layout and the result binding. Immutable: a hit only
/// reads it, a different shape gets another entry.
/// </summary>
/// <param name="Sql">The SQL text with its parameter markers.</param>
/// <param name="Parameters">The parameters in order, each with its provider type and its value check.</param>
/// <param name="Binding">What reads the result rows (a bound reader of the caller); opaque to the cache.</param>
internal sealed record StatementCacheEntry(string Sql, IReadOnlyList<StatementParameter> Parameters, object? Binding = null)
{
    /// <summary>The statement of this entry for one execution: the cached text with <paramref name="values"/>, in marker order.</summary>
    public SqlStatement Bind(object[] values) => new(Sql, values,
        Diagnostics.ValueMarks.Enabled ? Parameters.Select(static parameter => parameter.Field).ToArray() : null);

    /// <summary>Whether the SQL text and the parameter layout (names, types, nullability) are the same as <paramref name="other"/>'s, byte by byte.</summary>
    public bool SameStatementAs(StatementCacheEntry other)
    {
        if (!string.Equals(Sql, other.Sql, StringComparison.Ordinal) || Parameters.Count != other.Parameters.Count)
            return false;
        for (var i = 0; i < Parameters.Count; i++)
            if (!string.Equals(Parameters[i].Name, other.Parameters[i].Name, StringComparison.Ordinal)
                || Parameters[i].StorageType != other.Parameters[i].StorageType || Parameters[i].IsNullable != other.Parameters[i].IsNullable || Parameters[i].Field != other.Parameters[i].Field)
                return false;
        return true;
    }
}
