using System.Globalization;
using NpgsqlTypes;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

/// <summary>The values of one column of a batched write (card P1.F6.10), one entry per row, sent as one PostgreSQL array parameter.</summary>
/// <remarks>A value-type column is a <c>T?</c> list so that a NULL stays a NULL element; the list instance is reused for every run of the shape.</remarks>
internal abstract class PostgreSqlArrayBuffer
{
    /// <summary>The list handed to Npgsql as the parameter value.</summary>
    public abstract object Values { get; }

    public abstract int Count { get; }

    public abstract void Clear();

    public abstract void SetNull(int row);

    /// <summary>Sets the row's value from a stored value as <see cref="PostgreSqlValueConverter"/> returns it.</summary>
    public abstract void SetBoxed(int row, object value);

    /// <summary>The base Npgsql type of the column's array (never a sized type: the column itself checks length and scale).</summary>
    public static NpgsqlDbType BaseType(SchemaColumn column)
    {
        if (column.EnumFormat.IsText())
            return NpgsqlDbType.Text;
        return column.StorageType switch
        {
            SpoStorageType.Boolean => NpgsqlDbType.Boolean,
            SpoStorageType.Int32 => NpgsqlDbType.Integer,
            SpoStorageType.Int64 => NpgsqlDbType.Bigint,
            SpoStorageType.Decimal => NpgsqlDbType.Numeric,
            SpoStorageType.Double => NpgsqlDbType.Double,
            SpoStorageType.String => NpgsqlDbType.Text,
            SpoStorageType.Guid => NpgsqlDbType.Uuid,
            SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => NpgsqlDbType.TimestampTz,
            SpoStorageType.Binary => NpgsqlDbType.Bytea,
            SpoStorageType.DateOnly => NpgsqlDbType.Date,
            SpoStorageType.TimeOnly => NpgsqlDbType.Time,
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    /// <summary>The SQL type name of the column's array cast, without a size.</summary>
    public static string ArrayType(SchemaColumn column) => BaseType(column) switch
    {
        NpgsqlDbType.Text => "text[]",
        NpgsqlDbType.Boolean => "boolean[]",
        NpgsqlDbType.Integer => "integer[]",
        NpgsqlDbType.Bigint => "bigint[]",
        NpgsqlDbType.Numeric => "numeric[]",
        NpgsqlDbType.Double => "double precision[]",
        NpgsqlDbType.Uuid => "uuid[]",
        NpgsqlDbType.TimestampTz => "timestamptz[]",
        NpgsqlDbType.Bytea => "bytea[]",
        NpgsqlDbType.Date => "date[]",
        NpgsqlDbType.Time => "time[]",
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    public static PostgreSqlArrayBuffer Create(SchemaColumn column)
    {
        if (column.EnumFormat.IsText())
            return new RefBuffer<string>();
        return column.StorageType switch
        {
            SpoStorageType.Boolean => new ValueBuffer<bool>(),
            SpoStorageType.Int32 => new ValueBuffer<int>(),
            SpoStorageType.Int64 => new ValueBuffer<long>(),
            SpoStorageType.Decimal => new ValueBuffer<decimal>(),
            SpoStorageType.Double => new ValueBuffer<double>(),
            SpoStorageType.String => new RefBuffer<string>(),
            SpoStorageType.Guid => new ValueBuffer<Guid>(),
            SpoStorageType.DateTime or SpoStorageType.DateTimeOffset => new ValueBuffer<DateTime>(),
            SpoStorageType.Binary => new RefBuffer<byte[]>(),
            SpoStorageType.DateOnly => new ValueBuffer<DateOnly>(),
            SpoStorageType.TimeOnly => new ValueBuffer<TimeOnly>(),
            _ => throw new ArgumentOutOfRangeException(nameof(column)),
        };
    }

    internal sealed class ValueBuffer<T> : PostgreSqlArrayBuffer
        where T : struct
    {
        private readonly List<T?> _list = [];

        public override object Values => _list;

        public override int Count => _list.Count;

        public override void Clear() => _list.Clear();

        public void Set(int row, T value) => Put(row, value);

        public override void SetNull(int row) => Put(row, null);

        public override void SetBoxed(int row, object value) =>
            Put(row, value is T typed ? typed : (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture));

        private void Put(int row, T? value)
        {
            if (row == _list.Count)
                _list.Add(value);
            else
                _list[row] = value;
        }
    }

    internal sealed class RefBuffer<T> : PostgreSqlArrayBuffer
        where T : class
    {
        private readonly List<T?> _list = [];

        public override object Values => _list;

        public override int Count => _list.Count;

        public override void Clear() => _list.Clear();

        public void Set(int row, T value) => Put(row, value);

        public override void SetNull(int row) => Put(row, null);

        public override void SetBoxed(int row, object value) => Put(row, (T)value);

        private void Put(int row, T? value)
        {
            if (row == _list.Count)
                _list.Add(value);
            else
                _list[row] = value;
        }
    }
}
