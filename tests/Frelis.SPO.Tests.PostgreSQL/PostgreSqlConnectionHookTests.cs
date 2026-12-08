using Npgsql;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

[SpoEntity("a4c1e7f2-9b3d-4e85-8f16-2d7b0c5e9a32")]
public partial class Account : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class AccountModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Account.SpoMetadata];
}

public sealed class PostgreSqlConnectionHookTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private void CreateSchema()
    {
        Db.Execute("CREATE OR REPLACE FUNCTION app_lower(val text) RETURNS text AS $$ SELECT lower(val); $$ LANGUAGE sql IMMUTABLE;");
        Db.Execute("""
            CREATE TABLE "Account" ("Id" uuid NOT NULL, "Name" text NOT NULL, PRIMARY KEY ("Id"));
            CREATE UNIQUE INDEX "ux_account_name" ON "Account" (app_lower("Name"));
            CREATE TABLE "Tag" ("Id" serial PRIMARY KEY, "AccountId" uuid NOT NULL REFERENCES "Account" ("Id") ON DELETE CASCADE, "Label" text NOT NULL);
            """);
    }

    private ISpoObjectSpace Open(SpoSchemaMode mode = SpoSchemaMode.CheckOnly) =>
        new SpoModelBuilder().AddModule<AccountModule>().UseSchemaMode(mode)
            .Build(NewProvider()).OpenObjectSpace();

    [ConformanceFact]
    public void WithApplicationFunctionsAddUniqueViolationAndCascadingDeleteWork()
    {
        CreateSchema();
        Guid id;
        using (var space = Open())
        {
            var account = space.CreateObject<Account>();
            account.Name = "Ann";
            id = account.Id;
            space.CommitChanges();
        }

        using (var clash = Open())
        {
            clash.CreateObject<Account>().Name = "ANN";
            var ex = Assert.Throws<SpoUniqueViolationException>(() => clash.CommitChanges());
            Assert.Equal(SpoUniqueViolationException.ErrorCode, ex.Code);
            Assert.Equal("ux_account_name", ex.Constraint);
            Assert.IsType<PostgresException>(ex.InnerException);
        }

        Db.Execute($"INSERT INTO \"Tag\" (\"AccountId\", \"Label\") VALUES ('{id:D}', 'Vip')");
        Assert.Equal(1L, Db.Scalar("SELECT count(*) FROM \"Tag\""));

        using (var space = Open())
        {
            space.Delete(space.GetObjectByKey<Account>(id)!);
            space.CommitChanges();
        }

        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM \"Account\""));
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM \"Tag\""));
    }

    [ConformanceFact]
    public void TheProviderTakesApplicationDataSourceWithoutDisposingIt()
    {
        CreateSchema();
        var ds = ((PostgreSqlDatabase)Db).DataSource;

        using (var space = Open())
        {
            space.CreateObject<Account>().Name = "Bob";
            space.CommitChanges();
        }

        // The application's data source is still active and can execute commands after ObjectSpace is disposed
        using var cmd = ds.CreateCommand("SELECT \"Name\" FROM \"Account\" LIMIT 1");
        Assert.Equal("Bob", cmd.ExecuteScalar());
    }

    [ConformanceFact]
    public void TheParameterlessOpenSucceedsAndStringOpenIsRejected()
    {
        var provider = NewProvider();
        using var connection = provider.Open();
        Assert.NotNull(connection);

        Assert.Throws<InvalidOperationException>(() => provider.Open(""));
        Assert.Throws<InvalidOperationException>(() => provider.Open("data-source"));
    }
}
