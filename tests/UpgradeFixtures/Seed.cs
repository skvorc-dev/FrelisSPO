using System.Text;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.UpgradeFixtures;
using Npgsql;

if (args is not [var database, var connectionString])
    throw new ArgumentException("Supply the provider and a connection string for an empty fixture database.");

using var dataSource = database == "postgresql" ? NpgsqlDataSource.Create(connectionString) : null;
ISpoProvider provider = database switch
{
    "sqlite" => new SqliteProvider(),
    "postgresql" => new PostgreSqlProvider(dataSource!),
    "sqlserver" => new SqlServerProvider(connectionString),
    _ => throw new ArgumentException($"Unknown provider: {database}.")
};
var definition = UpgradeFixture.Definition();
using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
    provider.HasConnectionSource ? null : connectionString, options =>
    {
        UpgradeFixture.Configure(options);
        options.SchemaMode = SpoSchemaMode.RequireCurrent;
    }));

factory.Migrate();
var security = SpoSecurity.Create(definition, factory);
await security.SeedRolesAsync(UpgradeFixture.Tenant);

var actor = security.CreateContext(new SpoExternalIdentity
{
    UserId = "fixture writer",
    TenantId = UpgradeFixture.Tenant,
    Roles = [UpgradeFixture.WriterRole],
    AllowedCompanyIds = [UpgradeFixture.Company],
}).WithCompany(UpgradeFixture.Company);
using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = actor }))
{
    var record = space.CreateObject<UpgradeRecord>(UpgradeFixture.LiveRecord);
    record.Name = "historic record";
    record.Reference = UpgradeFixture.ProtectedReference;
    var deleted = space.CreateObject<UpgradeRecord>(UpgradeFixture.DeletedRecord);
    deleted.Name = "historic deleted record";
    var label = space.CreateObject<UpgradeLabel>(UpgradeFixture.Label);
    label.Name = "historic label";
    record.Labels.Add(label);
    using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(UpgradeFixture.DocumentText));
    record.Document = await SpoFile.FromStreamAsync(space, bytes, "document.txt");
    await space.CommitChangesAsync();
    space.Delete(deleted);
    await space.CommitChangesAsync();
}

using (var audit = factory.CreateSystemObjectSpace("seal upgrade fixture", SpoTenantScope.ForTenant(UpgradeFixture.Tenant)))
{
    await audit.Audit.SealAsync(ignoreLag: true);
    var verification = await audit.Audit.VerifyAsync();
    if (!verification.IsValid || verification.SealsChecked == 0 || verification.EntriesChecked == 0)
        throw new InvalidOperationException("The released version did not produce a verified, non-empty audit fixture.");
}

Console.WriteLine("Created and checked the upgrade fixture.");
