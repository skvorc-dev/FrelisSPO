using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using NpgsqlTypes;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <param name="Storage">The existing column's catalog type, which gives the parameter's type (for a list, the type of its elements).</param>
/// <param name="Value">The stored value, or for a key list the array of them.</param>
/// <param name="IsList">Whether <paramref name="Value"/> is an array sent as one PostgreSQL array of the element type.</param>
internal sealed record PostgreSqlExistingParameter(ExistingColumnStorage Storage, object Value, bool IsList = false) : IBoundValue
{
    internal NpgsqlDbType ParameterType => IsList ? TypeOf(Storage) | NpgsqlDbType.Array : TypeOf(Storage);

    internal static NpgsqlDbType TypeOf(ExistingColumnStorage storage) => storage.Kind switch
    {
        ExistingColumnKind.Int16 => NpgsqlDbType.Smallint,
        ExistingColumnKind.Int32 => NpgsqlDbType.Integer,
        ExistingColumnKind.Int64 => NpgsqlDbType.Bigint,
        ExistingColumnKind.Text => NpgsqlDbType.Text,
        ExistingColumnKind.BoundedText => NpgsqlDbType.Varchar,
        ExistingColumnKind.FixedText => NpgsqlDbType.Char,
        ExistingColumnKind.Decimal => NpgsqlDbType.Numeric,
        ExistingColumnKind.Timestamp => NpgsqlDbType.Timestamp,
        _ => throw new InvalidOperationException("The existing PostgreSQL column has no parameter type."),
    };
}
