using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Schema;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SchemaTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"spo-schema-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
    }

    private SqliteConnection Open() => new SqliteProvider().Open($"Data Source={_path}");

    private static void Ensure(SqliteConnection connection, SchemaModel model) =>
        SqliteSchemaInitializer.EnsureSchema(connection, model, SpoSchemaMode.CreateOrCheck);

    private static EntityMetadata Entity(string clrName, params PropertyMetadata[] properties) =>
        new(new EntityId(Guid.NewGuid()), clrName, properties);

    private static SchemaModel Schema(params EntityMetadata[] entities) =>
        SchemaBuilder.Build(CompiledModel.Build(entities, new SqliteProvider(), new HashSet<Frelis.SPO.Abstractions.Providers.SpoCapability>()));

    private static EntityMetadata Customer() => Entity("App.Customer",
        new PropertyMetadata(2, "Age", typeof(int), true),
        new PropertyMetadata(1, "Name", typeof(string), false));

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void EmptyDatabaseGetsAllTables()
    {
        using var connection = Open();
        Ensure(connection, Schema(Customer(), Entity("App.Order", new PropertyMetadata(1, "Total", typeof(decimal), false))));
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(name) FROM (SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name)";
        Assert.Equal("Customer,Order", command.ExecuteScalar());
    }

    [Fact]
    public void ACreatedSchemaHasAPlainIndexOnEveryReferenceColumnAndTheUniqueKeyOfAOneToOneReference()
    {
        // P1.F5c.1b: the tables as the schema builder describes references (a foreign key and an index; a unique key for one-to-one).
        var customer = new SchemaTable("Customer", [new SchemaColumn("Id", SpoStorageType.Guid, false)], ["Id"]);
        var order = new SchemaTable("Order", [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("Customer", SpoStorageType.Guid, false)], ["Id"])
        {
            ForeignKeys = [new SchemaForeignKey(["Customer"], "Customer", ["Id"])],
            Indexes = [new SchemaIndex("ix_Order_Customer", ["Customer"])],
        };
        var passport = new SchemaTable("Passport", [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("Customer", SpoStorageType.Guid, false)], ["Id"])
        {
            ForeignKeys = [new SchemaForeignKey(["Customer"], "Customer", ["Id"])],
            UniqueKeys = [["Customer"]],
        };
        using var connection = Open();
        Ensure(connection, new SchemaModel([customer, order, passport]));

        using var command = connection.CreateCommand();
        // Every index with its table, uniqueness and columns; the automatic indexes of the primary keys are left out.
        command.CommandText = """
            SELECT m.tbl_name || ':' || l.name || ':' || l."unique" || ':' || (SELECT group_concat(i.name) FROM pragma_index_info(l.name) i)
            FROM sqlite_master m JOIN pragma_index_list(m.tbl_name) l WHERE m.type = 'table' AND l.origin <> 'pk' ORDER BY 1
            """;
        var indexes = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                indexes.Add(reader.GetString(0));
        Assert.Equal(2, indexes.Count);
        Assert.Equal("Order:ix_Order_Customer:0:Customer", indexes[0]);
        Assert.StartsWith("Passport:", indexes[1], StringComparison.Ordinal);
        Assert.EndsWith(":1:Customer", indexes[1], StringComparison.Ordinal);

        // Opening again checks and changes nothing: the indexes are not created a second time.
        Ensure(connection, new SchemaModel([customer, order, passport]));
    }

    [Fact]
    public void ReopenedMatchingDatabaseIsUnchanged()
    {
        var schema = Schema(Customer());
        using (var connection = Open())
            Ensure(connection, schema);
        using var reopened = Open();
        Ensure(reopened, schema);
    }

    [Fact]
    public void TableNamedLikeSqliteInternalPrefixIsNotHidden()
    {
        var schema = Schema(Entity("App.SqliteData", new PropertyMetadata(1, "V", typeof(int), false)));
        using (var connection = Open())
            Ensure(connection, schema);
        using var reopened = Open();
        Ensure(reopened, schema);
    }

    [Fact]
    public void EntityWithBaseObjectFieldsGetsIdAsPrimaryKeyAndCreatesOnRealSqlite()
    {
        var entity = Entity("App.Doc",
            new PropertyMetadata(1000001, "Id", typeof(Guid), false),
            new PropertyMetadata(1, "Title", typeof(string), false));
        var schema = Schema(entity);
        var table = Assert.Single(schema.Tables);
        Assert.Equal(["Id"], table.PrimaryKey);
        Assert.Equal(["Id", "Title"], table.Columns.Select(c => c.Name));
        using var connection = Open();
        Ensure(connection, schema);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info('Doc') WHERE pk = 1";
        Assert.Equal("Id", command.ExecuteScalar());
    }

    [Fact]
    public void EntityWithoutBaseObjectHasNoPrimaryKey() =>
        Assert.Empty(Assert.Single(Schema(Customer()).Tables).PrimaryKey);

    [Fact]
    public void SchemaOrderFollowsFieldNumber()
    {
        var table = Assert.Single(Schema(Customer()).Tables);
        Assert.Equal(["Name", "Age"], table.Columns.Select(c => c.Name));
    }

    [Fact]
    public void MissingTableIsReportedAndNothingChanges()
    {
        using var connection = Open();
        Ensure(connection, Schema(Customer()));
        var ex = Assert.Throws<SpoSchemaMismatchException>(() =>
            Ensure(connection, Schema(Customer(), Entity("App.Order", new PropertyMetadata(1, "Total", typeof(int), false)))));
        Assert.Equal((SpoSchemaMismatchKind.MissingTable, "Order", "SPO1004"), (ex.Kind, ex.Table, ex.Code));
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table'";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Theory]
    [InlineData("CREATE TABLE \"Customer\" (\"Name\" TEXT NOT NULL)", "MissingColumn", "Age")]
    [InlineData("CREATE TABLE \"Customer\" (\"Name\" TEXT NOT NULL, \"Age\" INTEGER, \"Extra\" TEXT)", "ExtraColumn", "Extra")]
    [InlineData("CREATE TABLE \"Customer\" (\"Name\" INTEGER NOT NULL, \"Age\" INTEGER)", "ColumnDiffers", "Name")]
    [InlineData("CREATE TABLE \"Customer\" (\"Name\" TEXT, \"Age\" INTEGER)", "ColumnDiffers", "Name")]
    public void ColumnMismatchIsReportedAndNothingChanges(string existing, string kind, string column)
    {
        using var connection = Open();
        Run(connection, existing);
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Ensure(connection, Schema(Customer())));
        Assert.Equal((kind, "Customer", column), (ex.Kind.ToString(), ex.Table, ex.Column));
        Assert.Contains(column, ex.Message);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE name = 'Customer'";
        Assert.Equal(existing, command.ExecuteScalar());
    }

    [Fact]
    public void SameTableNameFromTwoNamespacesFailsBeforeAnythingIsWritten()
    {
        var ex = Assert.Throws<SpoModelException>(() => Schema(
            Entity("A.Customer", new PropertyMetadata(1, "Name", typeof(string), false)),
            Entity("B.Customer", new PropertyMetadata(1, "Name", typeof(string), false))));
        Assert.Equal("SPO1005", ex.Code);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void UnsupportedClrTypeFailsSchemaBuild()
    {
        var ex = Assert.Throws<SpoModelException>(() => Schema(Entity("App.C", new PropertyMetadata(1, "X", typeof(object), false))));
        Assert.Equal("SPO1006", ex.Code);
    }

    [Theory]
    [InlineData(typeof(bool), "INTEGER")]
    [InlineData(typeof(int), "INTEGER")]
    [InlineData(typeof(long), "INTEGER")]
    [InlineData(typeof(double), "REAL")]
    [InlineData(typeof(decimal), "TEXT")]
    [InlineData(typeof(string), "TEXT")]
    [InlineData(typeof(DateTimeOffset), "TEXT")]
    [InlineData(typeof(Guid), "BLOB")]
    [InlineData(typeof(byte[]), "BLOB")]
    [InlineData(typeof(DateTime), "INTEGER")]
    public void DdlPerStorageType(Type type, string sqlType)
    {
        var table = Assert.Single(Schema(Entity("App.T", new PropertyMetadata(1, "V", type, false))).Tables);
        Assert.Equal($"CREATE TABLE \"T\" (\"V\" {sqlType} NOT NULL)", SqliteDialect.Instance.RenderCreateTable(table));
    }

    [Theory]
    [InlineData(typeof(byte), SpoStorageType.Int32)]
    [InlineData(typeof(int), SpoStorageType.Int32)]
    [InlineData(typeof(uint), SpoStorageType.Int64)]
    [InlineData(typeof(long), SpoStorageType.Int64)]
    public void EnumMapsToIntegerStorageByUnderlyingType(Type underlying, SpoStorageType expected)
    {
        var column = Assert.Single(Assert.Single(Schema(Entity("App.T", new PropertyMetadata(1, "V", typeof(DayOfWeek), true, underlying))).Tables).Columns);
        Assert.Equal(expected, column.StorageType);
    }

    [Fact]
    public void DdlIncludesNullabilityAndPrimaryKey()
    {
        var table = new SchemaTable("T", [new("Id", SpoStorageType.Guid, false), new("Note", SpoStorageType.String, true)], ["Id"]);
        Assert.Equal("CREATE TABLE \"T\" (\"Id\" BLOB NOT NULL, \"Note\" TEXT, PRIMARY KEY (\"Id\"))", SqliteDialect.Instance.RenderCreateTable(table));
    }

    [Fact]
    public void DialectRejectsUnsafeIdentifier()
    {
        var table = new SchemaTable("T\"; DROP TABLE X; --", [new("V", SpoStorageType.Int32, false)]);
        Assert.Throws<ArgumentException>(() => SqliteDialect.Instance.RenderCreateTable(table));
    }

    [Fact]
    public void MismatchMessageIsLocalized()
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("de");
            Assert.Contains("fehlt", new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingTable, "T").Message);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("en", "cannot compare and so cannot index")]
    [InlineData("de", "nicht vergleichen und daher nicht indizieren kann")]
    [InlineData("es", "no puede comparar y por tanto no puede indexar")]
    [InlineData("hr", "ne može uspoređivati pa ga ne može ni indeksirati")]
    public void AnIndexOnADecimalStoredAsTextIsRefusedBeforeAnythingIsCreated(string culture, string expected)
    {
        // P1.F8.7, D-46: SQLite stores a decimal as text by default, which does not compare, so an index on it could never be used.
        var table = new SchemaTable("Price", [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("Amount", SpoStorageType.Decimal, false)], ["Id"])
        {
            Indexes = [new SchemaIndex("ix_Price_Amount", ["Amount"])],
        };
        using var connection = ((Frelis.SPO.Abstractions.Providers.ISpoProvider)new SqliteProvider()).Open($"Data Source=file:{Guid.NewGuid():N}?mode=memory&cache=shared");
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
            var error = Assert.Throws<Frelis.SPO.Core.Model.SpoModelException>(() => connection.EnsureSchema(new SchemaModel([table]), SpoSchemaMode.CreateOrCheck));
            Assert.Equal("SPO1121", error.Code);
            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
            Assert.Contains("ix_Price_Amount", error.Message, StringComparison.Ordinal);
            Assert.Contains("SQLite", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }

        // As a scaled integer it compares, and the index is created.
        var scaled = new SchemaTable("Price", [table.Columns[0], table.Columns[1] with { DecimalFormat = SpoDecimalFormat.ScaledInteger, Precision = 12, Scale = 2 }], ["Id"])
        {
            Indexes = table.Indexes,
        };
        connection.EnsureSchema(new SchemaModel([scaled]), SpoSchemaMode.CreateOrCheck);
        connection.EnsureSchema(new SchemaModel([scaled]), SpoSchemaMode.CheckOnly);
    }
}
