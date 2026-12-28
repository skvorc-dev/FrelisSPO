using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Security;

/// <summary>Checks that need no database: option validation and the default members of the security interface.</summary>
public sealed class SecurityReviewFollowUpTests
{
    private sealed class MinimalSecurity : ISpoSecurity
    {
        public SpoSecurityContext CreateContext(SpoExternalIdentity identity) => throw new NotSupportedException();

        public Task<SpoSecurityContext> CreateContextAsync(Guid? tenantId, Guid userKey, Guid securityStamp, Guid? companyId = null,
            IEnumerable<Guid>? allowedCompanies = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SeedRolesAsync(Guid? tenantId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SpoRuleProblem>> CheckRulesAsync(Guid? tenantId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> HasPermissionAsync(SpoSecurityContext context, string operation, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> CanAsync(SpoSecurityContext context, SpoOperations operation, Type entityType, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> CanAsync(SpoSecurityContext context, SpoOperations operation, SPOLiteObject obj, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task EveryDefaultSignInMemberReturnsANotSupportedTask()
    {
        ISpoSecurity security = new MinimalSecurity();
        var pending = new SpoPendingHandle("handle");
        var calls = new Func<Task>[]
        {
            () => security.SignInWithPasswordAsync(null, "user", "password"),
            () => security.SignInWithExternalAsync(null, "issuer", "subject"),
            () => security.CompletePasswordChangeAsync(null, pending, "password"),
            () => security.BeginTotpEnrollmentAsync(null!),
            () => security.BeginRequiredTotpEnrollmentAsync(null, pending),
            () => security.ConfirmTotpEnrollmentAsync(null, pending, "code"),
            () => security.CompleteWithTotpAsync(null, pending, "code"),
            () => security.CompleteWithRecoveryCodeAsync(null, pending, "code"),
            () => security.RegenerateRecoveryCodesAsync(null!),
            () => security.BeginPasskeyRegistrationAsync(null!),
            () => security.BeginRequiredPasskeyRegistrationAsync(null, pending),
            () => security.CompletePasskeyRegistrationAsync(null, pending, "{}"),
            () => security.BeginPasskeySignInAsync(null, "source"),
            () => security.BeginPasskeySecondFactorAsync(null, pending),
            () => security.CompletePasskeySignInAsync(null, pending, "{}"),
        };
        foreach (var call in calls)
        {
            var task = call();
            Assert.True(task.IsFaulted);
            await Assert.ThrowsAsync<NotSupportedException>(() => task);
        }
    }

    [Fact]
    public void AuditAccessIsExposedThroughTheSecurityFactory()
    {
        var factory = typeof(SpoSecurity).GetMethod("CreateAuditAccess", [typeof(ISpoSecurity)]);
        Assert.NotNull(factory);
        Assert.Equal(typeof(ISpoAuditAccess), factory.ReturnType);
        Assert.IsAssignableFrom<ISpoAuditAccess>(factory.Invoke(null, [new MinimalSecurity()]));
        Assert.False(typeof(SpoSecurity).Assembly.GetType("Frelis.SPO.Security.SecurityAuditAccess")?.IsPublic == true);
    }

    [Fact]
    public void TheContextItemsCallbackUsesTheOptionName()
    {
        Assert.NotNull(typeof(SpoSecurityOptions).GetMethod("ContextItems"));
        Assert.Null(typeof(SpoSecurityOptions).GetMethod("UseContextItems"));
    }

    [Fact]
    public void RecoveryCodeRegenerationHasOneMethodReturningTheResult()
    {
        var method = Assert.Single(typeof(ISpoSecurity).GetMethods(), candidate =>
            candidate.Name.StartsWith("RegenerateRecoveryCodes", StringComparison.Ordinal));
        Assert.Equal("RegenerateRecoveryCodesAsync", method.Name);
        Assert.Equal(typeof(Task<SpoRecoveryCodesResult>), method.ReturnType);
    }

    [Fact]
    public void TheNormalizedUserNameIsReadOnlyToApplications()
    {
        var name = typeof(SpoUser).GetProperty(nameof(SpoUser.NormalizedUserName));
        Assert.NotNull(name);
        Assert.NotNull(name.GetGetMethod());
        Assert.Null(name.GetSetMethod());
    }

    [Fact]
    public void AnExternalModelNamesTheOptionThatIsActuallyConfigured()
    {
        var passwordPolicy = Assert.Throws<SpoSecurityException>(() =>
            new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options.ExternalIdentity()));
        var removal = Assert.Throws<SpoSecurityException>(() =>
            new SpoModelBuilder().UseSecurity(options => options.RemovePasswordOnPasskey().ExternalIdentity()));
        var hashing = Assert.Throws<SpoSecurityException>(() =>
            new SpoModelBuilder().UseSecurity(options => options.PasswordHashing().ExternalIdentity()));
        var passkeys = Assert.Throws<SpoSecurityException>(() =>
            new SpoModelBuilder().UseSecurity(options => options.Passkeys("example.com", "https://example.com").ExternalIdentity()));

        Assert.Contains("SpoPasswordPolicy", passwordPolicy.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(SpoSecurityOptions.RemovePasswordOnPasskey), removal.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(SpoSecurityOptions.PasswordHashing), hashing.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(SpoSecurityOptions.Passkeys), passkeys.Message, StringComparison.Ordinal);
    }
}
