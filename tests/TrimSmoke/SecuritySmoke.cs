using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Frelis.SPO.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Frelis.SPO.Tests.TrimSmoke;

/// <summary>Creates a built-in user, seeds a role, signs in with a password and reads the resulting context.</summary>
internal static class SecuritySmoke
{
    private const string UserName = "smoke-user";
    private const string Password = "smoke-domain-password-42";

    internal static async Task RunAsync(string file)
    {
        var definition = new SpoModelBuilder()
            .UseSecurity(SpoPasswordPolicy.Default, options => options.Roles(roles => roles.Add("Smoke.Clerk")))
            .Define();
        var connection = new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();
        await using var services = new ServiceCollection().AddSpo(definition, options =>
        {
            options.Database = "sqlite";
            options.ConnectionString = connection;
            options.SchemaMode = SpoSchemaMode.RequireCurrent;
            options.AllowSystemObjectSpace = true;
        }).AddSpoSecurity().BuildServiceProvider();

        var factory = services.GetRequiredService<ISpoObjectSpaceFactory>();
        await factory.MigrateAsync();
        var users = services.GetRequiredService<ISpoUserService>();
        Guid id;
        await using (var space = factory.CreateSystemObjectSpace("security smoke seed"))
        {
            var user = await users.CreateUserAsync<SpoUser>(space, UserName, Password, mustChangePassword: false);
            await space.CommitChangesAsync();
            id = user.Id;
        }

        var security = services.GetRequiredService<ISpoSecurity>();
        var result = await security.SignInWithPasswordAsync(null, UserName, Password);
        if (result.Status != SpoSignInStatus.Succeeded || result.Context?.UserKey != id)
            throw new InvalidOperationException("Smoke check failed for the password sign-in.");
        var wrong = await security.SignInWithPasswordAsync(null, UserName, "wrong password 1234567");
        if (wrong.Status == SpoSignInStatus.Succeeded)
            throw new InvalidOperationException("Smoke check failed for the refused password.");
    }
}
