using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// D-122: a model checks the data source's database at its first open and then runs no schema statement. With CheckSchemaOnEveryOpen
// (D-117) every open reads one catalog fingerprint of the model's tables, because PostgreSQL has no schema change counter of its own.
public sealed class PostgreSqlSchemaCheckOnceTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private const string AccountDdl = "CREATE TABLE \"Account\" (\"Id\" uuid NOT NULL, \"Name\" text NOT NULL, PRIMARY KEY (\"Id\"))";

    private PostgreSqlDatabase Pg => (PostgreSqlDatabase)Db;

    // The per-open check: the tests below the default ones prove what the opt-in finds.
    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<AccountModule>().UseSchemaMode(mode).CheckSchemaOnEveryOpen().Build(NewProvider());

    private static SpoModel Model(Npgsql.NpgsqlDataSource dataSource, bool everyOpen) =>
        (everyOpen ? new SpoModelBuilder().CheckSchemaOnEveryOpen() : new SpoModelBuilder()).AddModule<AccountModule>().Build(new PostgreSqlProvider(dataSource));

    [ConformanceFact]
    public void TheSecondOpenRunsNoStatementByDefault()
    {
        using var log = new CommandLog();
        using var dataSource = Pg.CreateDataSource(builder => builder.UseLoggerFactory(log));
        var model = Model(dataSource, everyOpen: false);
        OpenAndClose(model);
        Assert.NotEmpty(log.Commands);
        Assert.Equal(1, model.CheckedSchemaCount);

        log.Clear();
        OpenAndClose(model);
        OpenAndClose(model);

        // Taking a connection from the data source is all an open does after the first one.
        Assert.Empty(log.Commands);
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [ConformanceFact]
    public void WithTheOptInEveryOpenRunsTheOneFingerprintStatement()
    {
        using var log = new CommandLog();
        using var dataSource = Pg.CreateDataSource(builder => builder.UseLoggerFactory(log));
        var model = Model(dataSource, everyOpen: true);
        for (var i = 0; i < 3; i++)
            OpenAndClose(model);

        log.Clear();
        OpenAndClose(model);

        var only = Assert.Single(log.Commands);
        Assert.Contains("pg_attribute", only, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AChangeOutsideIsNotLookedForAfterTheFirstOpenByDefault()
    {
        var model = new SpoModelBuilder().AddModule<AccountModule>().Build(NewProvider());
        OpenAndClose(model);

        Db.Execute("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer");

        using (var space = model.OpenObjectSpace())
        {
            space.CreateObject<Account>().Name = "a";
            space.CommitChanges();
        }

        // A new model, as after a restart, checks again and refuses the column.
        Assert.Throws<SpoSchemaMismatchException>(() => OpenAndClose(new SpoModelBuilder().AddModule<AccountModule>().Build(NewProvider())));
    }

    [ConformanceFact]
    public void TheRememberedIdentityHoldsNoPassword()
    {
        var provider = (PostgreSqlProvider)NewProvider();

        Assert.NotEmpty(provider.DatabaseIdentity);
        Assert.DoesNotContain("Password", provider.DatabaseIdentity, StringComparison.OrdinalIgnoreCase);
    }

    // Card P1.F10.4b: in tenant mode CheckOnly compares the foreign keys, so the fingerprint covers them and stands for the check.
    [ConformanceFact]
    public void InTenantModeTheFingerprintCoversTheForeignKeys()
    {
        var model = new SpoModelBuilder().AddModule<TenantIsolationModule>().UseTenantMode().Build(NewProvider());
        using (Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = new Guid("0195f3a0-0000-7000-8000-0000000000a1")))) { }
        using var connection = Pg.DataSource.OpenConnection();
        var before = PostgreSqlSchemaFingerprint.Read(connection, null, model.Schema, SpoSchemaMode.CheckOnly);
        Assert.NotNull(before);

        var foreignKey = model.Schema.Tables.First(t => t.Name == "TiAccount").ForeignKeys[0].Name;
        Db.Execute($"ALTER TABLE \"TiAccount\" DROP CONSTRAINT \"{foreignKey}\"");

        Assert.NotEqual(before, PostgreSqlSchemaFingerprint.Read(connection, null, model.Schema, SpoSchemaMode.CheckOnly));
    }

    private string? Fingerprint(SpoSchemaMode mode = SpoSchemaMode.CheckOnly)
    {
        using var connection = Pg.DataSource.OpenConnection();
        return PostgreSqlSchemaFingerprint.Read(connection, null, Model(mode).Schema, mode);
    }

    private static void OpenAndClose(SpoModel model)
    {
        using (model.OpenObjectSpace()) { }
    }

    [ConformanceFact]
    public void SchemaIsCheckedOnceAcrossOpens()
    {
        var model = Model();
        for (var i = 0; i < 3; i++)
        {
            using var space = model.OpenObjectSpace();
            space.CreateObject<Account>().Name = $"a{i}";
            space.CommitChanges();
        }

        // The first open creates the schema, so its token changed during the check; the second records it and the third skips.
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [ConformanceTheory]
    [InlineData("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer NOT NULL DEFAULT 0", SpoSchemaMismatchKind.ExtraColumn)]
    [InlineData("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer", SpoSchemaMismatchKind.ExtraColumn)]
    [InlineData("ALTER TABLE \"Account\" DROP COLUMN \"Name\"", SpoSchemaMismatchKind.MissingColumn)]
    [InlineData("ALTER TABLE \"Account\" ALTER COLUMN \"Name\" TYPE varchar(20)", SpoSchemaMismatchKind.ColumnDiffers)]
    [InlineData("ALTER TABLE \"Account\" ALTER COLUMN \"Name\" DROP NOT NULL", SpoSchemaMismatchKind.ColumnDiffers)]
    [InlineData("DROP TABLE \"Account\"; CREATE TABLE \"Other\" (\"X\" integer)", SpoSchemaMismatchKind.MissingTable)]
    public void ChangeOutsideAfterACheckedOpenIsFoundAtTheNextOpen(string ddl, SpoSchemaMismatchKind expected)
    {
        var model = Model();
        OpenAndClose(model);
        OpenAndClose(model);
        Assert.Equal(1, model.CheckedSchemaCount);

        Db.Execute(ddl);

        var error = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace());
        Assert.Contains(error.Differences, d => d.Kind == expected);
    }

    [ConformanceFact]
    public void PrimaryKeyChangedOutsideIsFoundInCheckOnly()
    {
        Db.Execute(AccountDdl);
        var model = Model(SpoSchemaMode.CheckOnly);
        OpenAndClose(model);
        Assert.Equal(1, model.CheckedSchemaCount);

        Db.Execute("ALTER TABLE \"Account\" DROP CONSTRAINT \"Account_pkey\"; ALTER TABLE \"Account\" ADD PRIMARY KEY (\"Name\")");

        var error = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace());
        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.KeyDiffers);
    }

    [ConformanceFact]
    public void IndexKeyCollationChangedOutsideIsFoundAfterACheckedOpen()
    {
        var builder = new SpoModelBuilder().AddModule<DxTaggedModule>().CheckSchemaOnEveryOpen();
        OpenAndClose(builder.Build(NewProvider()));
        var model = builder.UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        OpenAndClose(model);
        OpenAndClose(model);
        Assert.Equal(1, model.CheckedSchemaCount);

        Db.Execute("""
            DROP INDEX "ix_DxTagged_Label";
            CREATE INDEX "ix_DxTagged_Label" ON "DxTagged" ("Label" COLLATE "POSIX");
            """);

        var error = Assert.Throws<SpoSchemaMismatchException>(() => OpenAndClose(model));
        Assert.Contains(error.Differences, difference => difference is
            { Kind: SpoSchemaMismatchKind.IndexDiffers, Index: "ix_DxTagged_Label", Column: "Label" });
    }

    [ConformanceFact]
    public void TableDroppedAndRecreatedEquallyIsCheckedAgain()
    {
        Db.Execute(AccountDdl);
        var before = Fingerprint();

        Db.Execute("DROP TABLE \"Account\"; " + AccountDdl);

        Assert.NotNull(before);
        Assert.NotEqual(before, Fingerprint());
    }

    [ConformanceFact]
    public void UnrelatedTableChangeDoesNotMatter()
    {
        var model = Model();
        OpenAndClose(model);
        OpenAndClose(model);
        var before = Fingerprint();

        Db.Execute("CREATE TABLE \"Other\" (\"X\" integer); ALTER TABLE \"Other\" ADD COLUMN \"Y\" text; CREATE INDEX ix_other ON \"Other\" (\"X\")");
        Db.Execute("CREATE INDEX ix_account_name ON \"Account\" (\"Name\")");

        Assert.Equal(before, Fingerprint());
        OpenAndClose(model);
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [ConformanceFact]
    public void CheckedFingerprintOfOneModeDoesNotSkipAnotherMode()
    {
        Db.Execute(AccountDdl.Replace("PRIMARY KEY", "\"Extra\" integer, PRIMARY KEY", StringComparison.Ordinal));

        // CheckOnly allows a nullable extra column; CreateOrCheck needs an exact match. Each mode keeps its own record.
        OpenAndClose(Model(SpoSchemaMode.CheckOnly));
        Assert.Equal(Fingerprint(SpoSchemaMode.CheckOnly), Fingerprint(SpoSchemaMode.CreateOrCheck));
        Assert.Throws<SpoSchemaMismatchException>(() => Model().OpenObjectSpace());
    }

    [ConformanceFact]
    public void MissingTableAndHistoryModesHaveNoFingerprint()
    {
        Assert.Null(Fingerprint());
        Db.Execute(AccountDdl);
        Assert.NotNull(Fingerprint(SpoSchemaMode.CheckOnly));
        Assert.Null(Fingerprint(SpoSchemaMode.RequireCurrent));
        Assert.Null(Fingerprint(SpoSchemaMode.Migrate));
    }

    [ConformanceFact]
    public async Task OpenOnTheApplicationsTransactionUsesTheFingerprint()
    {
        Db.Execute(AccountDdl);
        var model = Model(SpoSchemaMode.CheckOnly);
        await using var connection = await Pg.DataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        for (var i = 0; i < 2; i++)
        {
            using var space = model.OpenObjectSpace(connection, transaction);
            space.CreateObject<Account>().Name = $"t{i}";
            await space.CommitChangesAsync(CancellationToken.None);
        }

        await transaction.CommitAsync();
        Assert.Equal(1, model.CheckedSchemaCount);
    }
}
