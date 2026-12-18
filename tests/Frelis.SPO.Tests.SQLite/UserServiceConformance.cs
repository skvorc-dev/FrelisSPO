using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Built-in user administration on SQLite.
public sealed class UserServiceTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.UserServiceTests(fixture), IClassFixture<SqliteFixture>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreparedAccountLockSurvivesATransientCommitRetry(bool initiallyLocked)
    {
        var definition = new SpoModelBuilder().UseSecurity(options => options
            .PasswordLogin(SpoPasswordLogin.Disabled).Roles(roles => roles.Add("Test.Admin").Administrative())).Define();
        var armed = false;
        var failures = 0;
        void FailOnce(string kind)
        {
            if (armed && kind.StartsWith("update", StringComparison.Ordinal))
            {
                armed = false;
                failures++;
                throw new SqliteException("synthetic transient write failure", 10);
            }
        }
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: FailOnce, onRows: (kind, _) => FailOnce(kind));
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                options.RetryOnTransientError(1, TimeSpan.FromMilliseconds(1));
            }));
        var security = SpoSecurity.Create(definition, factory);
        var users = SpoSecurity.CreateUserService(definition);
        await security.SeedRolesAsync(null);
        Guid adminId, adminStamp, userId, previousStamp;
        await using (var setup = factory.CreateSystemObjectSpace("test onboarding"))
        {
            var admin = users.CreateUser<SpoUser>(setup, "retry-admin");
            users.AddExternalLogin(setup, admin, "test", "retry admin");
            users.AssignRole(setup, admin, "Test.Admin", Guid.Empty);
            var user = users.CreateUser<SpoUser>(setup, "retry-user");
            users.AddExternalLogin(setup, user, "test", "retry user");
            if (initiallyLocked)
                users.Lock(setup, user);
            await setup.CommitChangesAsync();
            (adminId, adminStamp, userId, previousStamp) = (admin.Id, admin.SecurityStamp, user.Id, user.SecurityStamp);
        }
        var context = await security.CreateContextAsync(null, adminId, adminStamp);
        await using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context }))
        {
            var user = Assert.IsType<SpoUser>(space.GetObjectByKey<SpoUser>(userId));
            if (initiallyLocked)
                await users.UnlockAsync(space, user);
            else
                await users.LockAsync(space, user);
            armed = true;
            await space.CommitChangesAsync();
        }
        Assert.Equal(1, failures);
        await using var check = factory.CreateSystemObjectSpace("test verify");
        var persisted = Assert.IsType<SpoUser>(check.GetObjectByKey<SpoUser>(userId));
        Assert.NotEqual(previousStamp, persisted.SecurityStamp);
        if (initiallyLocked)
            Assert.NotNull(await security.CreateContextAsync(null, userId, persisted.SecurityStamp));
        else
            await Assert.ThrowsAsync<SpoSecurityException>(() => security.CreateContextAsync(null, userId, persisted.SecurityStamp));
    }
}
