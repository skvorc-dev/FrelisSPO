using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The JSON form of a long list (card P1.F5e.10b, D-191): values are written by the serializer, and what it cannot carry exactly is refused.</summary>
public sealed class SqliteJsonListTests
{
    private static readonly ISqlDialect Dialect = SqliteDialect.Instance;
    private static readonly SchemaColumn Text = new("t", SpoStorageType.String, false);

    [Fact]
    public void EveryValueIsEscapedData()
    {
        var list = Dialect.KeyInJson(Text, ["\"],\"x", "\\", "a\0b"])!;

        Assert.Equal(["\"],\"x", "\\", "a\0b"], System.Text.Json.JsonSerializer.Deserialize<string[]>(list.Json)!);
        Assert.Equal("\"t\" IN (SELECT value FROM json_each($p0))", list.Predicate("\"t\"", "$p0"));
    }

    [Fact]
    public void BytesTravelAsHexadecimal()
    {
        var list = Dialect.KeyInJson(new SchemaColumn("b", SpoStorageType.Binary, false), [new byte[] { 0, 255 }])!;

        Assert.Equal("[\"00FF\"]", list.Json);
        Assert.Contains("unhex(value)", list.Predicate("\"b\"", "$p0"), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatCannotBeCarriedExactlyIsRefused()
    {
        Assert.Null(Dialect.KeyInJson(Text, ["ok", "half \ud800 pair"]));
        Assert.Null(Dialect.KeyInJson(new SchemaColumn("d", SpoStorageType.Double, false), [1.5]));
        Assert.Null(Dialect.KeyInJson(Text, ["ok", new byte[] { 1 }]));
    }
}
