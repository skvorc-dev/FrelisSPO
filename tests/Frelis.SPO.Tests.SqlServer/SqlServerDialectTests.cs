using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The Transact-SQL forms of the SQL Server dialect (card P1.F12.4). The text tests render without a server; the tests at the end run
/// the rendered statements and check what the server answers.
/// </summary>
public sealed class SqlServerDialectTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    internal static readonly SchemaTable Item = new(
        "Item",
        [
            new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false),
            new SchemaColumn("Name", SpoStorageType.String, IsNullable: false),
            new SchemaColumn("Note", SpoStorageType.String, IsNullable: true),
            new SchemaColumn("Rank", SpoStorageType.Int32, IsNullable: true),
            new SchemaColumn("Amount", SpoStorageType.Int32, IsNullable: false),
        ],
        ["Id"]);

    private static readonly SchemaTable Code = new("Code", [new SchemaColumn("Key", SpoStorageType.String, IsNullable: false), new SchemaColumn("Label", SpoStorageType.String, IsNullable: false)], ["Key"]);

    internal static SqlRenderer Renderer(string schema = "dbo") => new(new SqlServerDialect(schema), (_, value, _) => value ?? DBNull.Value);

    private static string Where(SpoPredicate predicate) =>
        Renderer().Select(new SpoQuery(Item, predicate, [], null, null, ["Id"])).Text["SELECT [Id] FROM [dbo].[Item] WHERE ".Length..];

    private static SpoQuery All(int? skip = null, int? take = null, params SpoOrdering[] order) => new(Item, null, order, skip, take, ["Id"]);

    // Card P1.F2b.5: the provider's renderer hands the dialect each value bound to its column, so a type literal must come out of the
    // bound value, in the stored order of SqlServerGuids, exactly as a parameter of the same column would carry it.
    [Fact]
    public void AStoredLiteralOfABoundGuidIsTheStoredGuidInsideIt()
    {
        var type = new Guid("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f902");
        var column = new SchemaColumn("spo_type", SpoStorageType.Guid, IsNullable: false);
        var bound = new Frelis.SPO.Provider.SqlServer.Data.SqlServerBound(column,
            Frelis.SPO.Provider.SqlServer.Data.SqlServerValueConverter.ToStored(column, type, "Document"), 0);
        var expected = "CONVERT(uniqueidentifier, '" + SqlServerGuids.ToStored(type).ToString("D", System.Globalization.CultureInfo.InvariantCulture) + "')";

        Assert.Equal(expected, new SqlServerDialect("dbo").Literal(column, bound));
        Assert.Equal(expected, new SqlServerDialect("dbo").Literal(column, SqlServerGuids.ToStored(type)));
        Assert.Equal("N'a''b'", new SqlServerDialect("dbo").Literal(column, new Frelis.SPO.Provider.SqlServer.Data.SqlServerBound(
            new SchemaColumn("spo_type", SpoStorageType.String, IsNullable: false), "a'b", 0)));
    }

    [Fact]
    public void ATextEqualityAlsoComparesTheLengthAndStaysTwoValued()
    {
        Assert.Equal("([Name] IS NOT NULL AND [Name] = @p0 AND DATALENGTH([Name]) = DATALENGTH(@p0))",
            Where(new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, "a")));
        Assert.Equal("([Note] IS NULL OR [Note] <> @p0 OR DATALENGTH([Note]) <> DATALENGTH(@p0))",
            Where(new SpoComparisonPredicate("Note", SpoComparisonOperator.NotEqual, "a")));
        // A value that is not text keeps the null-safe operator.
        Assert.Equal("([Rank] IS NOT DISTINCT FROM @p0)", Where(new SpoComparisonPredicate("Rank", SpoComparisonOperator.Equal, 1)));
        Assert.Equal("([Rank] IS DISTINCT FROM @p0)", Where(new SpoComparisonPredicate("Rank", SpoComparisonOperator.NotEqual, 1)));
    }

    [Fact]
    public void AnOrderingComparisonOfANullableColumnIsTwoValuedWithoutAFunction()
    {
        Assert.Equal("([Rank] IS NOT NULL AND [Rank] < @p0)", Where(new SpoComparisonPredicate("Rank", SpoComparisonOperator.LessThan, 5)));
        Assert.Equal("([Amount] >= @p0)", Where(new SpoComparisonPredicate("Amount", SpoComparisonOperator.GreaterThanOrEqual, 5)));
        Assert.Equal("(NOT ([Rank] IS NOT NULL AND [Rank] < @p0))",
            Where(new SpoNotPredicate(new SpoComparisonPredicate("Rank", SpoComparisonOperator.LessThan, 5))));
    }

    [Fact]
    public void AConstantPredicateIsAComparisonOfConstants()
    {
        Assert.Equal("(1 = 1)", Where(new SpoConstantPredicate(true)));
        Assert.Equal("((1 = 0) OR ([Note] IS NULL))", Where(new SpoOrPredicate(new SpoConstantPredicate(false), new SpoNullCheckPredicate("Note", true))));
        Assert.Equal("(1 = 0)", Where(new SpoKeyInPredicate(["Id"], [])));
    }

    [Fact]
    public void CountNamesTheColumnOfItsDerivedTableAndExistsIsACase()
    {
        Assert.Equal("SELECT COUNT(*) FROM (SELECT 1 AS [c] FROM [dbo].[Item]) AS [t]", Renderer().Count(All()).Text);
        Assert.Equal("SELECT CASE WHEN EXISTS(SELECT 1 FROM [dbo].[Item] WHERE ([Note] IS NULL)) THEN 1 ELSE 0 END",
            Renderer().Exists(All() with { Where = new SpoNullCheckPredicate("Note", true) }).Text);
        Assert.Equal("SELECT AVG(CAST([Amount] AS float)) FROM (SELECT [Amount] FROM [dbo].[Item]) AS [t]",
            Renderer().Aggregate(All(), SpoAggregate.Average, "Amount", out _).Text);
    }

    [Fact]
    public void PagingUsesOffsetAndFetchAndAddsTheKeyOrderWhenTheQueryHasNone()
    {
        const string select = "SELECT [Id] FROM [dbo].[Item]";

        Assert.Equal(select, Renderer().Select(All()).Text);
        Assert.Equal(select + " ORDER BY [Name] DESC OFFSET @p0 ROWS FETCH NEXT @p1 ROWS ONLY",
            Renderer().Select(All(10, 5, new SpoOrdering("Name", true))).Text);
        Assert.Equal(select + " ORDER BY [Id] ASC OFFSET @p0 ROWS FETCH NEXT @p1 ROWS ONLY", Renderer().Select(All(take: 5)).Text);
        Assert.Equal(select + " ORDER BY [Id] ASC OFFSET @p0 ROWS", Renderer().Select(All(skip: 3)).Text);

        var paged = Renderer().Select(All(10, 5, new SpoOrdering("Name", true)));
        Assert.Equal([10, 5], paged.Parameters);
        var first = Renderer().Select(All(take: 5));
        Assert.Equal([0, 5], first.Parameters);
    }

    [Fact]
    public void ATakeOfZeroSkipsEveryRowBecauseFetchRefusesZero()
    {
        var statement = Renderer().Select(All(take: 0, order: new SpoOrdering("Name", false)));

        Assert.Equal("SELECT [Id] FROM [dbo].[Item] ORDER BY [Name] ASC OFFSET @p0 ROWS", statement.Text);
        Assert.Equal([long.MaxValue], statement.Parameters);
    }

    [Fact]
    public void APagedCountOrdersInsideItsDerivedTable() =>
        Assert.Equal("SELECT COUNT(*) FROM (SELECT 1 AS [c] FROM [dbo].[Item] ORDER BY [Id] ASC OFFSET @p0 ROWS FETCH NEXT @p1 ROWS ONLY) AS [t]",
            Renderer().Count(All(take: 5)).Text);

    [Fact]
    public void AStatementByATextKeyComparesTheLengthToo()
    {
        var key = new[] { (Code.Columns[0], (object)"A") };

        Assert.Equal("SELECT [Key], [Label] FROM [dbo].[Code] WHERE [Key] = @p0 AND DATALENGTH([Key]) = DATALENGTH(@p0)", Renderer().ReadRow(Code, key).Text);
        Assert.Equal("DELETE FROM [dbo].[Code] WHERE [Key] = @p0 AND DATALENGTH([Key]) = DATALENGTH(@p0)", Renderer().Delete(Code, key, null).Text);
        Assert.Equal("UPDATE [dbo].[Code] SET [Label] = @p0 WHERE [Key] = @p1 AND DATALENGTH([Key]) = DATALENGTH(@p1)",
            Renderer().Update(Code, [(Code.Columns[1], "x")], key, null).Text);
    }

    [Fact]
    public void AKeyListIsAnInListForOneValueColumnAndWrittenOutForTextAndForSeveralColumns()
    {
        var one = Guid.Empty;

        Assert.Equal("([Id] IN (@p0, @p1))", Where(new SpoKeyInPredicate(["Id"], [[one], [one]])));
        Assert.Equal("(([Name] = @p0 AND DATALENGTH([Name]) = DATALENGTH(@p0)) OR ([Name] = @p1 AND DATALENGTH([Name]) = DATALENGTH(@p1)))",
            Where(new SpoKeyInPredicate(["Name"], [["a"], ["b"]])));
        Assert.Equal("(([Id] = @p0 AND [Amount] = @p1) OR ([Id] = @p2 AND [Amount] = @p3))",
            Where(new SpoKeyInPredicate(["Id", "Amount"], [[one, 1], [one, 2]])));
    }

    [Theory]
    [InlineData(SpoStringMatchKind.StartsWith, "{0} + N'%'")]
    [InlineData(SpoStringMatchKind.EndsWith, "N'%' + {0}")]
    [InlineData(SpoStringMatchKind.Contains, "N'%' + {0} + N'%'")]
    public void AStringMatchIsLikeWithEverySpecialCharacterOfTheValueEscaped(SpoStringMatchKind kind, string pattern)
    {
        const string escaped = @"REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@p0, N'\', N'\\'), N'%', N'\%'), N'_', N'\_'), N'[', N'\['), N']', N'\]')";

        Assert.Equal($@"([Note] IS NOT NULL AND [Note] LIKE {string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, escaped)} ESCAPE N'\')",
            Where(new SpoStringMatchPredicate("Note", kind, "50%")));
    }

    [Fact]
    public void TablesAreQualifiedWithTheProvidersSchemaAlsoInAJoin()
    {
        var order = new SchemaTable("Order", [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("ItemId", SpoStorageType.Guid, false)], ["Id"]);
        var query = new SpoQuery(order, null, [], null, null, ["Id"])
        {
            Alias = "o",
            Join = new SpoJoin(new SpoQuery(Item, null, [], null, null, ["Name"]) { Alias = "i" }, "ItemId", "Id"),
        };

        Assert.Equal("SELECT [o].[Id], [i].[Name] FROM [sales].[Order] AS [o] INNER JOIN [sales].[Item] AS [i] ON [o].[ItemId] = [i].[Id]",
            Renderer("sales").Select(query).Text);
        Assert.Equal("INSERT INTO [sales].[Code] ([Key], [Label]) VALUES (@p0, @p1)", Renderer("sales").Insert(Code, ["a", "b"]).Text);
    }

    [Fact]
    public void CountsAndIntegerSumsOfAGroupAreSixtyFourBit()
    {
        var dialect = new SqlServerDialect("dbo");

        // COUNT and SUM(int) are 32 bit on SQL Server; a group's count and sum are read as 64-bit integers, as on the other providers.
        Assert.Equal("COUNT_BIG(*)", dialect.CountExpression("*"));
        Assert.Equal("COUNT_BIG([Total])", dialect.CountExpression("[Total]"));
        Assert.Equal("SUM(CAST([Qty] AS bigint))", dialect.SumExpression("[Qty]", new SchemaColumn("Qty", SpoStorageType.Int32, false)));
        Assert.Equal("SUM([Big])", dialect.SumExpression("[Big]", new SchemaColumn("Big", SpoStorageType.Int64, false)));
        Assert.Equal("SUM([Total])", dialect.SumExpression("[Total]", new SchemaColumn("Total", SpoStorageType.Decimal, false) { Precision = 18, Scale = 4 }));
    }

    [Fact]
    public void TheDialectDeclaresItsLimitsAndTypes()
    {
        var dialect = new SqlServerDialect("dbo");

        Assert.Equal((128, 2098), (dialect.MaxIdentifierLength, dialect.MaxParameters));
        Assert.Equal("@p7", dialect.ParameterMarker(7));
        Assert.Equal("uniqueidentifier", dialect.ColumnType(Item.Columns[0]));
        Assert.Equal("nvarchar(max)", dialect.ColumnType(Item.Columns[1]));
        Assert.Equal("nvarchar(450)", SqlServerDialect.ColumnType(Item.Columns[1], 450));
        Assert.Equal("int", dialect.ColumnType(Item.Columns[3]));
        Assert.Equal("decimal(18,4)", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.Decimal, false) { Precision = 18, Scale = 4 }));
        Assert.Equal("datetime2(6)", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.DateTimeOffset, false)));
        Assert.Equal("time(6)", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.TimeOnly, false)));
        Assert.Equal("varbinary(max)", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.Binary, false)));
        Assert.Equal("float(53)", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.Double, false)));
        Assert.Equal("bit", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.Boolean, false)));
        Assert.Equal("bigint", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.Int64, false)));
        Assert.Equal("date", dialect.ColumnType(new SchemaColumn("A", SpoStorageType.DateOnly, false)));
    }

    [Fact]
    public void AGuidLiteralIsTheStoredFormAndItsTextExpressionPutsTheBytesBack()
    {
        var guid = new Guid("00112233-4455-6677-8899-aabbccddeeff");

        Assert.Equal("CONVERT(uniqueidentifier, 'ffeeddcc-bbaa-9988-6677-001122334455')", SqlServerDialect.GuidLiteral(guid));
        Assert.Equal(
            "STUFF(STUFF(STUFF(STUFF(LOWER(CONVERT(char(32), SUBSTRING(CONVERT(binary(16), [Id]), 11, 6) + SUBSTRING(CONVERT(binary(16), [Id]), 9, 2) + " +
            "SUBSTRING(CONVERT(binary(16), [Id]), 7, 2) + SUBSTRING(CONVERT(binary(16), [Id]), 5, 2) + SUBSTRING(CONVERT(binary(16), [Id]), 1, 4), 2)), " +
            "9, 0, '-'), 14, 0, '-'), 19, 0, '-'), 24, 0, '-')",
            SqlServerDialect.GuidAsText("[Id]"));
    }

    [Fact]
    public void LockHintsLockWaitAndSavepointsRenderTransactSqlForms()
    {
        var dialect = new SqlServerDialect("dbo");

        Assert.Equal(string.Empty, dialect.LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None, noWait: false));
        Assert.Equal(string.Empty, dialect.LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None, noWait: true));
        Assert.Equal(" WITH (REPEATABLEREAD, ROWLOCK)", dialect.LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared, noWait: false));
        Assert.Equal(" WITH (REPEATABLEREAD, ROWLOCK, NOWAIT)", dialect.LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared, noWait: true));
        Assert.Equal(" WITH (UPDLOCK, ROWLOCK)", dialect.LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive, noWait: false));
        Assert.Equal(" WITH (UPDLOCK, ROWLOCK, NOWAIT)", dialect.LockHint(Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive, noWait: true));

        Assert.Equal("SET LOCK_TIMEOUT 0", dialect.LockWaitStatement(0));
        Assert.Equal("SET LOCK_TIMEOUT 1500", dialect.LockWaitStatement(1500));
        Assert.Equal("SET LOCK_TIMEOUT 2147483647", dialect.LockWaitStatement(int.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => dialect.LockWaitStatement(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => dialect.LockWaitStatement((long)int.MaxValue + 1));

        var savepoint = new Frelis.SPO.Abstractions.Providers.SpoSavepoint(1, 42);
        Assert.True(savepoint.Name.Length <= 32);
        Assert.Equal("SAVE TRANSACTION spo_1_42", dialect.CreateSavepoint(savepoint));
        Assert.Null(dialect.ReleaseSavepoint(savepoint));
        Assert.Equal("ROLLBACK TRANSACTION spo_1_42", dialect.RollbackToSavepoint(savepoint));
    }

    // ---- against a server ----

    private static List<object?> Run(SqlServerDatabase db, SqlStatement statement)
    {
        using var connection = new SqlConnection(db.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = statement.Text;
        for (var i = 0; i < statement.Parameters.Count; i++)
        {
            var value = statement.Parameters[i] is Guid guid ? SqlServerGuids.ToStored(guid) : statement.Parameters[i];
            command.Parameters.AddWithValue("@p" + i, value);
        }
        var values = new List<object?>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            values.Add(reader.IsDBNull(0) ? null : reader.GetValue(0));
        return values;
    }

    // Names: "A", "A " (a trailing space), "50%", "5_0", "[x]", "back\slash", "plain"; Note and Rank are NULL for "plain".
    private static SqlServerDatabase Seeded(SqlServerFixture fixture)
    {
        var db = fixture.CreateDatabase();
        try
        {
            var table = $"[{db.Schema}].[Item]";
            db.Execute($"CREATE TABLE {table} ([Id] uniqueidentifier NOT NULL PRIMARY KEY, [Name] nvarchar(450) COLLATE Latin1_General_100_BIN2 NOT NULL, " +
                "[Note] nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL, [Rank] int NULL, [Amount] int NOT NULL)");
            var names = new[] { "A", "A ", "50%", "5_0", "[x]", @"back\slash", "plain" };
            for (var i = 0; i < names.Length; i++)
            {
                var id = SqlServerGuids.ToStored(new Guid($"00000000-0000-0000-0000-00000000000{i + 1}"));
                var optional = names[i] == "plain" ? "NULL, NULL" : $"N'{names[i]}', {i}";
                db.Execute($"INSERT INTO {table} ([Id], [Name], [Note], [Rank], [Amount]) VALUES ('{id:D}', N'{names[i]}', {optional}, {i})");
            }
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static List<object?> Names(SqlServerDatabase db, SpoPredicate? where, int? skip = null, int? take = null, bool ordered = true) =>
        Run(db, Renderer(db.Schema).Select(new SpoQuery(Item, where, ordered ? [new SpoOrdering("Amount", false)] : [], skip, take, ["Name"])));

    [ConformanceFact]
    public void ATrailingSpaceMakesADifferentValueInEqualityInAListAndInAKeyLookup()
    {
        using var db = Seeded(fixture);

        Assert.Equal(["A"], Names(db, new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, "A")));
        Assert.Equal(["A "], Names(db, new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, "A ")));
        Assert.Equal(6, Names(db, new SpoComparisonPredicate("Name", SpoComparisonOperator.NotEqual, "A")).Count);
        Assert.Equal(["A ", "plain"], Names(db, new SpoKeyInPredicate(["Name"], [["A "], ["plain"], ["plain "]])));

        var byKey = new SchemaTable("Item", [Item.Columns[1], Item.Columns[4]], ["Name"]);
        Assert.Empty(Run(db, Renderer(db.Schema).ReadRow(byKey, [(byKey.Columns[0], "A  ")])));
        Assert.Single(Run(db, Renderer(db.Schema).ReadRow(byKey, [(byKey.Columns[0], "A ")])));
    }

    [ConformanceTheory]
    [InlineData(SpoStringMatchKind.Contains, "%", "50%")]
    [InlineData(SpoStringMatchKind.Contains, "_", "5_0")]
    [InlineData(SpoStringMatchKind.StartsWith, "[", "[x]")]
    [InlineData(SpoStringMatchKind.EndsWith, "]", "[x]")]
    [InlineData(SpoStringMatchKind.Contains, @"\", @"back\slash")]
    [InlineData(SpoStringMatchKind.StartsWith, "5_", "5_0")]
    [InlineData(SpoStringMatchKind.EndsWith, "0%", "50%")]
    public void AStringMatchTakesItsValueLiterally(SpoStringMatchKind kind, string text, string expected)
    {
        using var db = Seeded(fixture);
        Assert.Equal([expected], Names(db, new SpoStringMatchPredicate("Note", kind, text)));
    }

    [ConformanceFact]
    public void AStringMatchIsOrdinalAndAnEmptyValueMatchesEveryTextThatIsNotNull()
    {
        using var db = Seeded(fixture);

        Assert.Empty(Names(db, new SpoStringMatchPredicate("Note", SpoStringMatchKind.StartsWith, "a")));
        Assert.Equal(6, Names(db, new SpoStringMatchPredicate("Note", SpoStringMatchKind.Contains, "")).Count);
        Assert.Equal(["A "], Names(db, new SpoStringMatchPredicate("Note", SpoStringMatchKind.EndsWith, " ")));
    }

    [ConformanceFact]
    public void TheNullRulesAreThoseOfTheOtherProviders()
    {
        using var db = Seeded(fixture);
        var lessThanTwo = new SpoComparisonPredicate("Rank", SpoComparisonOperator.LessThan, 2);

        Assert.Equal(["A", "A "], Names(db, lessThanTwo));
        // NOT of a comparison with a NULL column is true, as in C#: the row with the NULL rank is in.
        Assert.Equal(["50%", "5_0", "[x]", @"back\slash", "plain"], Names(db, new SpoNotPredicate(lessThanTwo)));
        Assert.Equal(6, Names(db, new SpoComparisonPredicate("Rank", SpoComparisonOperator.NotEqual, 0)).Count);
        Assert.Equal(["plain"], Names(db, new SpoNullCheckPredicate("Note", true)));
        Assert.Empty(Names(db, new SpoConstantPredicate(false)));
        Assert.Equal(7, Names(db, new SpoConstantPredicate(true)).Count);
    }

    [ConformanceFact]
    public void PagingCountAndExistsAnswerAsOnTheOtherProviders()
    {
        using var db = Seeded(fixture);
        var renderer = Renderer(db.Schema);

        Assert.Equal(["50%", "5_0"], Names(db, null, skip: 2, take: 2));
        Assert.Equal(["[x]", @"back\slash", "plain"], Names(db, null, skip: 4));
        Assert.Empty(Names(db, null, take: 0));
        Assert.Equal(3, Names(db, null, take: 3, ordered: false).Count);
        Assert.Equal([7], Run(db, renderer.Count(new SpoQuery(Item, null, [], null, null))));
        Assert.Equal([2], Run(db, renderer.Count(new SpoQuery(Item, null, [], 5, 10))));
        Assert.Equal([1], Run(db, renderer.Exists(new SpoQuery(Item, new SpoNullCheckPredicate("Note", true), [], null, null))));
        Assert.Equal([0], Run(db, renderer.Exists(new SpoQuery(Item, new SpoConstantPredicate(false), [], null, null))));
        Assert.Equal([3.0], Run(db, renderer.Aggregate(new SpoQuery(Item, null, [], null, null), SpoAggregate.Average, "Amount", out _)));
    }

    [ConformanceFact]
    public void TheServersTextOfAGuidIsTheNetTextAndALiteralFindsTheRow()
    {
        using var db = Seeded(fixture);
        var guid = new Guid("0198a7c2-5b1e-7c3d-9a4f-0123456789ab");
        db.Execute($"INSERT INTO [{db.Schema}].[Item] ([Id], [Name], [Amount]) VALUES ({SqlServerDialect.GuidLiteral(guid)}, N'guid', 99)");

        var text = db.Scalar($"SELECT {SqlServerDialect.GuidAsText("[Id]")} FROM [{db.Schema}].[Item] WHERE [Id] = {SqlServerDialect.GuidLiteral(guid)}");

        Assert.Equal(guid.ToString("D"), text);
        Assert.Equal(["guid"], Names(db, new SpoKeyInPredicate(["Id"], [[guid]])));
    }

    [Fact]
    public void ARenderedTextValueIsBoundAsBoundedTextNotAsMax()
    {
        // Card P1.F6.A16: a MAX parameter compared with a bounded column keeps the predicate out of the index seek or scan.
        var column = new SchemaColumn("category", SpoStorageType.String, IsNullable: false);
        var shortText = SqlServerParameters.FromValue("@p0", new SqlServerBound(column, "Alpha", 0, Rendered: true));
        var longest = SqlServerParameters.FromValue("@p0", new SqlServerBound(column, new string('a', 4000), 0, Rendered: true));
        var tooLong = SqlServerParameters.FromValue("@p0", new SqlServerBound(column, new string('a', 4001), 0, Rendered: true));

        Assert.Equal((System.Data.SqlDbType.NVarChar, 4000), (shortText.SqlDbType, shortText.Size));
        Assert.Equal((System.Data.SqlDbType.NVarChar, 4000), (longest.SqlDbType, longest.Size));
        // Longer than nvarchar(4000): MAX, so the driver never cuts the value and it cannot match another row.
        Assert.Equal((System.Data.SqlDbType.NVarChar, -1), (tooLong.SqlDbType, tooLong.Size));
        Assert.Equal(4001, ((string)tooLong.Value).Length);
    }

    [Fact]
    public void ASavedOrSizedTextKeepsItsSize()
    {
        var column = new SchemaColumn("category", SpoStorageType.String, IsNullable: false);
        // A saved value of an nvarchar(max) column stays MAX; a value of a bounded column keeps the column's length.
        var saved = SqlServerParameters.FromValue("@p0", new SqlServerBound(column, "Alpha", 0));
        var bounded = SqlServerParameters.FromValue("@p0", new SqlServerBound(column, "Alpha", -100, Rendered: true));
        var number = SqlServerParameters.FromValue("@p0",
            new SqlServerBound(new SchemaColumn("amount", SpoStorageType.Int32, IsNullable: false), 200, 0, Rendered: true));

        Assert.Equal(-1, saved.Size);
        Assert.Equal(100, bounded.Size);
        Assert.Equal(System.Data.SqlDbType.Int, number.SqlDbType);
    }
}
