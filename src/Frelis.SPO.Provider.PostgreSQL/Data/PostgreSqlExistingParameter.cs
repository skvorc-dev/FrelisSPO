using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using NpgsqlTypes;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

internal sealed record PostgreSqlExistingParameter(ExistingColumnStorage Storage, object Value) : IBoundValue
{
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
