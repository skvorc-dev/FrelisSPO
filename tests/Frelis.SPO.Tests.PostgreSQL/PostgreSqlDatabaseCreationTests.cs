using Npgsql;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// Creating a missing PostgreSQL database in <c>CreateOrCheck</c> and <c>Migrate</c> (card P1.F12.17):
/// identifier validation, missing rights (<c>SPO1250</c>), concurrent factories, <c>MaintenanceDatabase</c>, and application-owned sources (<c>SPO1251</c>).
/// </summary>
public sealed class PostgreSqlDatabaseCreationTests : IDisposable
{
    private const string PasswordMarker = "SecretMarker9A3F";
    private readonly List<string> _createdDatabases = [];
    private readonly List<string> _createdRoles = [];

    public void Dispose()
    {
        var admin = PostgreSqlServer.ConnectionString;
        if (admin is null)
            return;

        foreach (var database in _createdDatabases)
            ExecuteAdmin(admin, $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");

        foreach (var role in _createdRoles)
            ExecuteAdmin(admin, $"DROP ROLE IF EXISTS \"{role}\"");
    }

    private string NewMissingDatabaseName()
    {
        var name = PostgreSqlDatabase.NewDatabaseName("scratch");
        _createdDatabases.Add(name);
        return name;
    }

    private static string ConnectionStringFor(string database)
    {
        var admin = PostgreSqlServer.ConnectionString ?? throw new InvalidOperationException(PostgreSqlServer.Problem);
        return new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;
    }

    private static bool DatabaseExists(string admin, string database)
    {
        using var connection = new NpgsqlConnection(admin);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM pg_database WHERE datname = @name";
        command.Parameters.Add(new NpgsqlParameter("@name", NpgsqlTypes.NpgsqlDbType.Text) { Value = database });
        return command.ExecuteScalar() is not (null or DBNull);
    }

    private static void ExecuteAdmin(string admin, string sql)
    {
        try
        {
            using var connection = new NpgsqlConnection(admin);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
        }
    }

    private static SpoModelDefinition SimpleDefinition() =>
        new SpoModelBuilder().AddModule<VisitModule>().Define();

    private static SchemaTable VisitTableSchema()
    {
        using var unused = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused");
        return new SpoModelBuilder().AddModule<VisitModule>().Build(new PostgreSqlProvider(unused)).Schema.Tables.Single();
    }

    [Theory]
    [InlineData("evil\"; DROP DATABASE postgres; --")]
    [InlineData("evil'; DROP DATABASE postgres; --")]
    [InlineData("123starts_with_digit")]
    [InlineData("bad space")]
    [InlineData("bad-hyphen")]
    [InlineData("")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void HostileOrInvalidDatabaseNameIsRefusedByIdentifierRulesBeforeAnyStatement(string hostileName)
    {
        var connectionString = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 1,
            Username = "postgres",
            Password = PasswordMarker,
            Database = hostileName,
        }.ConnectionString;

        var ex = Assert.Throws<SpoModelException>(() => PostgreSqlDatabaseCreator.CreateIfMissing(connectionString, "postgres"));

        Assert.Equal(SpoModelException.InvalidName, ex.Code);
        Assert.IsAssignableFrom<ArgumentException>(ex.InnerException);
        Assert.DoesNotContain(PasswordMarker, ex.Message, StringComparison.Ordinal);
        if (hostileName.Length > 0)
            Assert.DoesNotContain(hostileName, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MaintenanceDatabaseOptionDefaultsToPostgresAndRejectsBlankValues()
    {
        var options = new PostgreSqlProviderOptions();
        Assert.Equal("postgres", options.MaintenanceDatabase);

        options.MaintenanceDatabase = "custom_maint";
        Assert.Equal("custom_maint", options.MaintenanceDatabase);

        Assert.Throws<ArgumentNullException>(() => options.MaintenanceDatabase = null!);
        Assert.Throws<ArgumentException>(() => options.MaintenanceDatabase = "");
        Assert.Throws<ArgumentException>(() => options.MaintenanceDatabase = "   ");
    }

    [Fact]
    public void MaintenanceDatabaseSettingIsAcceptedByFactoryAndBlankValueIsSpo1135()
    {
        const string unused = $"Host=127.0.0.1;Port=1;Username=spo;Password={PasswordMarker};Database=app;Timeout=3";
        using var factory = SpoDataLayers.Create(d => d.Default(SimpleDefinition(), o => o.UseProvider(
            PostgreSqlProviderFactory.ProviderKey,
            new SpoProviderSettings([
                new KeyValuePair<string, string?>(SpoProviderSettings.ConnectionStringKey, unused),
                new KeyValuePair<string, string?>(PostgreSqlProviderFactory.MaintenanceDatabaseKey, "custom_maint"),
            ]))));
        Assert.NotNull(factory);

        var error = Assert.Throws<SpoModelException>(() => new PostgreSqlProviderFactory().Create(new SpoProviderSettings([
            new KeyValuePair<string, string?>(SpoProviderSettings.ConnectionStringKey, unused),
            new KeyValuePair<string, string?>(PostgreSqlProviderFactory.MaintenanceDatabaseKey, "   "),
        ])));
        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains(PostgreSqlProviderFactory.MaintenanceDatabaseKey, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordMarker, error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task CreateOrCheckCreatesAMissingDatabaseAndSchemaAndSecondRunChangesNothing()
    {
        var admin = PostgreSqlServer.ConnectionString!;
        var dbName = NewMissingDatabaseName();
        var cs = ConnectionStringFor(dbName);
        var definition = SimpleDefinition();
        var day = new DateOnly(2026, 11, 21);

        Assert.False(DatabaseExists(admin, dbName));

        await using (var factory = SpoDataLayers.Create(d => d.Default(definition, o =>
        {
            o.SchemaMode = SpoSchemaMode.CreateOrCheck;
            o.UsePostgreSql(cs);
        })))
        {
            await using var space = factory.CreateObjectSpace();
            var visit = space.CreateObject<Visit>();
            visit.Day = day;
            visit.Start = new TimeOnly(9, 30);
            await space.CommitChangesAsync();
        }

        Assert.True(DatabaseExists(admin, dbName));

        // Second factory on the created database: CheckOnly and CreateOrCheck both succeed and read the row.
        await using (var second = SpoDataLayers.Create(d => d.Default(definition, o =>
        {
            o.SchemaMode = SpoSchemaMode.CreateOrCheck;
            o.UsePostgreSql(cs);
        })))
        {
            await second.ActivateAsync();
            await using var space = second.CreateObjectSpace();
            var rows = await space.Query<Visit>().ToListAsync();
            Assert.Single(rows);
            Assert.Equal(day, rows[0].Day);
        }
    }

    [ConformanceFact]
    public async Task MigrateCreatesAMissingDatabaseAndAppliesMigrationsAndSecondRunChangesNothing()
    {
        var admin = PostgreSqlServer.ConnectionString!;
        var dbName = NewMissingDatabaseName();
        var cs = ConnectionStringFor(dbName);
        var day = new DateOnly(2026, 11, 22);

        var migration = new CreateTableMigration(VisitTableSchema());
        var migrated = new SpoModelBuilder()
            .AddModule<VisitModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 1, "Initial", migration, null, false)])
            .UseSchemaMode(SpoSchemaMode.Migrate)
            .Define();

        Assert.False(DatabaseExists(admin, dbName));

        await using (var factory = SpoDataLayers.Create(d => d.Default(migrated, o => o.UsePostgreSql(cs))))
        {
            await factory.MigrateAsync();
            await using var space = factory.CreateObjectSpace();
            var visit = space.CreateObject<Visit>();
            visit.Day = day;
            visit.Start = new TimeOnly(10, 45);
            await space.CommitChangesAsync();
        }

        Assert.True(DatabaseExists(admin, dbName));

        await using (var second = SpoDataLayers.Create(d => d.Default(migrated, o =>
        {
            o.SchemaMode = SpoSchemaMode.RequireCurrent;
            o.UsePostgreSql(cs);
        })))
        {
            await second.ActivateAsync();
            await using var space = second.CreateObjectSpace();
            Assert.Equal(day, Assert.Single(await space.Query<Visit>().ToListAsync()).Day);
        }
    }

    [ConformanceFact]
    public void CustomMaintenanceDatabaseIsUsedWhenCreatingAMissingDatabase()
    {
        var admin = PostgreSqlServer.ConnectionString!;
        var maintDb = NewMissingDatabaseName();
        var targetDb = NewMissingDatabaseName();

        ExecuteAdmin(admin, $"CREATE DATABASE \"{maintDb}\"");
        Assert.False(DatabaseExists(admin, targetDb));

        using var factory = SpoDataLayers.Create(d => d.Default(SimpleDefinition(), o =>
        {
            o.SchemaMode = SpoSchemaMode.CreateOrCheck;
            o.UsePostgreSql(ConnectionStringFor(targetDb), p => p.MaintenanceDatabase = maintDb);
        }));
        factory.Activate();

        Assert.True(DatabaseExists(admin, targetDb));
    }

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.CheckOnly)]
    [InlineData(SpoSchemaMode.RequireCurrent)]
    public void CheckOnlyAndRequireCurrentNeverCreateAMissingDatabase(SpoSchemaMode mode)
    {
        var admin = PostgreSqlServer.ConnectionString!;
        var dbName = NewMissingDatabaseName();
        var definition = new SpoModelBuilder()
            .AddModule<VisitModule>()
            .UseMigrations([new SpoMigrationRegistration("app", 1, "Initial", new CreateTableMigration(VisitTableSchema()), null, false)])
            .Define();

        using var factory = SpoDataLayers.Create(d => d.Default(definition, o =>
        {
            o.SchemaMode = mode;
            o.UsePostgreSql(ConnectionStringFor(dbName));
        }));

        var ex = Assert.Throws<SpoModelException>(() => factory.Activate());

        Assert.Equal(SpoModelException.DataLayerOpenFailed, ex.Code);
        Assert.False(DatabaseExists(admin, dbName));
    }

    [ConformanceFact]
    public void RoleWithoutCreateDatabaseRightFailsWithSpo1250NamingRightAndDatabaseNeverConnectionString()
    {
        var admin = PostgreSqlServer.ConnectionString!;
        var role = "spo_nocreatedb_" + Guid.NewGuid().ToString("N")[..12];
        var dbName = NewMissingDatabaseName();
        _createdRoles.Add(role);

        ExecuteAdmin(admin, $"CREATE ROLE \"{role}\" WITH LOGIN NOSUPERUSER NOCREATEDB PASSWORD '{PasswordMarker}'");

        var restricted = new NpgsqlConnectionStringBuilder(admin)
        {
            Username = role,
            Password = PasswordMarker,
            Database = dbName,
        }.ConnectionString;

        using var factory = SpoDataLayers.Create(d => d.Default(SimpleDefinition(), o =>
        {
            o.SchemaMode = SpoSchemaMode.CreateOrCheck;
            o.UsePostgreSql(restricted);
        }));

        var ex = Assert.Throws<SpoModelException>(() => factory.Activate());

        Assert.Equal(SpoModelException.DatabaseCreateDenied, ex.Code);
        Assert.Contains("create database", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(dbName, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordMarker, ex.Message, StringComparison.Ordinal);
        Assert.False(DatabaseExists(admin, dbName));
    }

    [ConformanceFact]
    public async Task TwoFactoriesStartingAtOnceEndWithOneDatabaseAndBothWorking()
    {
        var admin = PostgreSqlServer.ConnectionString!;
        var dbName = NewMissingDatabaseName();
        var cs = ConnectionStringFor(dbName);
        var definition = SimpleDefinition();

        await using var first = SpoDataLayers.Create(d => d.Default(definition, o =>
        {
            o.SchemaMode = SpoSchemaMode.CreateOrCheck;
            o.UsePostgreSql(cs);
        }));
        await using var second = SpoDataLayers.Create(d => d.Default(definition, o =>
        {
            o.SchemaMode = SpoSchemaMode.CreateOrCheck;
            o.UsePostgreSql(cs);
        }));

        await Task.WhenAll(first.ActivateAsync(), second.ActivateAsync());

        Assert.True(DatabaseExists(admin, dbName));

        await using (var s1 = first.CreateObjectSpace())
        {
            s1.CreateObject<Visit>().Day = new DateOnly(2026, 11, 21);
            await s1.CommitChangesAsync();
        }
        await using (var s2 = second.CreateObjectSpace())
        {
            s2.CreateObject<Visit>().Day = new DateOnly(2026, 11, 22);
            await s2.CommitChangesAsync();
        }
        await using (var s3 = first.CreateObjectSpace())
        {
            Assert.Equal(2, (await s3.Query<Visit>().ToListAsync()).Count);
        }
    }

    [ConformanceTheory]
    [InlineData(SpoSchemaMode.CreateOrCheck)]
    [InlineData(SpoSchemaMode.Migrate)]
    public async Task ApplicationOwnedConnectionSourceNeverCreatesAMissingDatabase(SpoSchemaMode mode)
    {
        var admin = PostgreSqlServer.ConnectionString!;
        var dbName = NewMissingDatabaseName();
        var cs = ConnectionStringFor(dbName);
        var definition = mode == SpoSchemaMode.Migrate
            ? new SpoModelBuilder()
                .AddModule<VisitModule>()
                .UseMigrations([new SpoMigrationRegistration("app", 1, "Initial", new CreateTableMigration(VisitTableSchema()), null, false)])
                .Define()
            : SimpleDefinition();

        await using var dataSource = NpgsqlDataSource.Create(cs);
        await using var factory = SpoDataLayers.Create(d => d.Default(definition, o =>
        {
            o.SchemaMode = mode;
            o.UsePostgreSql(dataSource);
        }));

        var ex = mode == SpoSchemaMode.Migrate
            ? await Assert.ThrowsAsync<SpoModelException>(() => factory.MigrateAsync())
            : Assert.Throws<SpoModelException>(() => factory.Activate());

        Assert.Equal(SpoModelException.ApplicationDatabaseNotCreated, ex.Code);
        Assert.False(DatabaseExists(admin, dbName));
    }

    private sealed class CreateTableMigration(SchemaTable table) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) =>
            m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
            {
                MaxLength = c.MaxLength,
                Format = c.StorageType switch
                {
                    SpoStorageType.Guid => c.GuidFormat.ToString(),
                    SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
                    _ => null,
                },
            }), table.PrimaryKey);
    }
}
