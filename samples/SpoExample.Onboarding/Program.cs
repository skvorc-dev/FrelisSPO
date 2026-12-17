using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Security;

const string adminRole = "Onboarding.Administrator";
var companies = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
var policy = SpoPasswordPolicy.Default;
var definition = new SpoModelBuilder()
    .UseCompanyMode()
    .UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals())
    .UseSecurity(policy, security => security.Roles(roles => roles.Add(adminRole).Administrative()))
    .Define();

var path = Path.Combine(Path.GetTempPath(), $"spo-onboarding-{Guid.CreateVersion7():N}.sqlite");
try
{
    var provider = new SqliteProvider(options => options.PoolConnections(false));
    using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider, $"Data Source={path}",
        options => options.AllowSystemObjectSpace = true));
    var security = SpoSecurity.Create(definition, factory);
    var users = SpoSecurity.CreateUserService(definition);
    await security.SeedRolesAsync(tenantId: null);

    Guid userId;
    Guid stamp;
    await using (var onboarding = factory.CreateSystemObjectSpace("provision the first administrator"))
    {
        if (onboarding.Query<SpoUser>().Any())
            throw new InvalidOperationException("The onboarding database already contains users.");

        // This demo uses a temporary database. For a permanent account, supply the operator's provisional password
        // through a trusted channel and require replacement. Never write it to the application log.
        var provisionalPassword = policy.GeneratePassword(24);
        var administrator = await users.CreateUserAsync<SpoUser>(onboarding, "bootstrap", provisionalPassword, mustChangePassword: true);
        foreach (var company in companies)
        {
            await users.AllowCompanyAsync(onboarding, administrator, company);
            await users.AssignRoleAsync(onboarding, administrator, adminRole, company);
        }
        await onboarding.CommitChangesAsync();
        userId = administrator.Id;
        stamp = administrator.SecurityStamp;
    }

    // This is a trusted host check of the stored grants after onboarding. Ordinary sign-in is a separate operation.
    foreach (var company in companies)
    {
        var context = await security.CreateContextAsync(null, userId, stamp, company);
        if (!await security.HasPermissionAsync(context, "security.manage"))
            throw new InvalidOperationException("The administrator is missing a company grant.");
    }
    Console.WriteLine($"Created the first user with password replacement required and administrator access in {companies.Length} companies.");
}
finally
{
    File.Delete(path);
    File.Delete(path + "-shm");
    File.Delete(path + "-wal");
}
