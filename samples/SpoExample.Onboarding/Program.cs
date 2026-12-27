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
    var provider = new SqliteProvider(options => options.PoolConnections = false);
    using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider, $"Data Source={path}",
        options => options.AllowSystemObjectSpace = true));
    var security = SpoSecurity.Create(definition, factory);
    var users = SpoSecurity.CreateUserService(definition);
    await security.SeedRolesAsync(tenantId: null);

    // The sample uses a disposable database. Real onboarding accepts a provisional password through a trusted channel.
    var provisionalPassword = policy.GeneratePassword(24);
    await using (var onboarding = factory.CreateSystemObjectSpace("provision the first administrator"))
    {
        if (onboarding.Query<SpoUser>().Any())
            throw new InvalidOperationException("The onboarding database already contains users.");

        var administrator = await users.CreateUserAsync<SpoUser>(onboarding, "bootstrap", provisionalPassword, mustChangePassword: true);
        foreach (var company in companies)
        {
            await users.AllowCompanyAsync(onboarding, administrator, company);
            await users.AssignRoleAsync(onboarding, administrator, adminRole, company);
        }
        await onboarding.CommitChangesAsync();
    }

    var firstSignIn = await security.SignInWithPasswordAsync(null, "bootstrap", provisionalPassword);
    if (firstSignIn is not { Status: SpoSignInStatus.PasswordChangeRequired, Pending: { } continuation })
        throw new InvalidOperationException("The administrator must replace the provisional password.");
    var completed = await security.CompletePasswordChangeAsync(null, continuation, policy.GeneratePassword(24));
    if (completed is not { Status: SpoSignInStatus.Succeeded, Context: { } signedIn })
        throw new InvalidOperationException("The administrator could not complete sign-in.");

    foreach (var company in companies)
    {
        var context = signedIn.WithCompany(company);
        if (!await security.HasPermissionAsync(context, "security.manage"))
            throw new InvalidOperationException("The administrator is missing a company grant.");
    }
    Console.WriteLine($"Completed first sign-in and verified administrator access in {companies.Length} companies.");
}
finally
{
    File.Delete(path);
    File.Delete(path + "-shm");
    File.Delete(path + "-wal");
}
