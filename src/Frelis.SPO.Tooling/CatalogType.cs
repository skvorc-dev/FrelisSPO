using System.Globalization;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Tooling;

internal readonly record struct CatalogType(SpoStorageType? StorageType, int? MaxLength = null, int? Precision = null, int? Scale = null)
{
    internal static CatalogType Sqlite(string native)
    {
        var (name, first, second) = Declaration(native);
        return name.ToUpperInvariant() switch
        {
            "INTEGER" or "INT" or "TINYINT" or "SMALLINT" or "MEDIUMINT" or "BIGINT" or "UNSIGNED BIG INT" or "INT2" or "INT8" =>
                new(SpoStorageType.Int64),
            "CHARACTER" or "CHAR" or "VARCHAR" or "VARYING CHARACTER" or "NCHAR" or "NATIVE CHARACTER" or "NVARCHAR" or "TEXT" or "CLOB" =>
                new(SpoStorageType.String, first),
            "NUMERIC" or "DECIMAL" => new(SpoStorageType.Decimal, Precision: first, Scale: second),
            "REAL" or "DOUBLE" or "DOUBLE PRECISION" or "FLOAT" => new(SpoStorageType.Double),
            "BOOLEAN" => new(SpoStorageType.Boolean),
            "DATE" => new(SpoStorageType.DateOnly),
            "TIME" => new(SpoStorageType.TimeOnly),
            "DATETIME" => new(SpoStorageType.DateTime),
            "BLOB" => new(SpoStorageType.Binary),
            _ => default,
        };
    }

    internal static CatalogType PostgreSql(string typeName, string native, bool builtIn)
    {
        if (!builtIn)
            return default;

        var (_, first, second) = Declaration(native);
        return typeName switch
        {
            "bool" => new(SpoStorageType.Boolean),
            "int2" or "int4" => new(SpoStorageType.Int32),
            "int8" => new(SpoStorageType.Int64),
            "numeric" => new(SpoStorageType.Decimal, Precision: first, Scale: second),
            "float4" or "float8" => new(SpoStorageType.Double),
            "text" or "varchar" or "bpchar" => new(SpoStorageType.String, first),
            "uuid" => new(SpoStorageType.Guid),
            "timestamp" or "timestamptz" => new(SpoStorageType.DateTime),
            "bytea" => new(SpoStorageType.Binary),
            "date" => new(SpoStorageType.DateOnly),
            "time" => new(SpoStorageType.TimeOnly),
            _ => default,
        };
    }

    private static (string Name, int? First, int? Second) Declaration(string native)
    {
        var start = native.IndexOf('(', StringComparison.Ordinal);
        var end = native.IndexOf(')', StringComparison.Ordinal);
        if (start < 0 || end <= start)
            return (native.Trim(), null, null);

        var arguments = native.AsSpan(start + 1, end - start - 1);
        var separator = arguments.IndexOf(',');
        return separator < 0
            ? (native[..start].Trim(), Integer(arguments), null)
            : (native[..start].Trim(), Integer(arguments[..separator]), Integer(arguments[(separator + 1)..]));
    }

    private static int? Integer(ReadOnlySpan<char> value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
}
