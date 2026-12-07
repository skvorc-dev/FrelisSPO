using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// Server-side permission snapshot provider (card P1.F14.16, D-178 (3)): agrees with <see cref="ISpoSecurity.CanAsync{T}"/> and
/// <see cref="ISpoSecurity.HasPermissionAsync"/>, marks criteria rules as <see cref="SpoRemoteGrant.SomeRows"/>, lists protected fields with
/// read/write denials, omits unexposed classes, bumps <c>SecurityVersion</c> on rule changes, and refuses unsealed contexts (<c>SPO1295</c>).
/// </summary>
public abstract class PermissionSnapshotProviderTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int AccessRead = 1;
    private const int AccessCreate = 2;
    private const int AccessUpdate = 4;
    private const int AccessDelete = 8;
    private const int AccessSearch = 16;
    private const int AccessAllWithSearch = AccessRead | AccessCreate | AccessUpdate | AccessDelete | AccessSearch;

    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-00000001416a");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-00000001416b");

    [ConformanceFact]
    public async Task SnapshotAgreesWithCanAsyncMarksCriteriaSomeRowsAndHidesUnexposedClasses()
    {
        var definition = new SpoModelBuilder()
            .AddModule<RuleModelModule>()
            .UseTenantMode()
            .UseCompanyMode()
            .UseSecurity(o =>
            {
                o.ExternalIdentity();
                o.ProtectField<RuleEmployee>(e => e.Salary);
                o.Roles(r =>
                {
                    r.Add("Snap.Clerk")
                        .Allow<RuleEmployee>(SpoOperations.Read | SpoOperations.Write, e => e.Salary < 100)
                        .Allow<RuleEmployee>(SpoOperations.Create)
                        .AllowOperation("employees.review");
                    r.Add("Snap.Viewer")
                        .Allow<RuleEmployee>(SpoOperations.Read)
                        .AllowField<RuleEmployee>(e => e.Salary, SpoOperations.Read);
                });
            })
            .Define();

        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        await factory.ActivateAsync();
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(TenantA);

        var snapshotProvider = Assert.IsAssignableFrom<ISpoPermissionSnapshotProvider>(definition.Options.ContextAdmission);
        var employeeId = RuleEmployee.SpoMetadata.Id.Value;
        var assetId = RuleAsset.SpoMetadata.Id.Value;
        var salaryField = RuleEmployee.SpoMetadata.Properties.Single(p => p.ClrName == nameof(RuleEmployee.Salary)).Number;

        // Only RuleEmployee is exposed; RuleAsset is NOT exposed.
        IReadOnlyList<(Guid EntityId, int AccessMask)> exposed = [(employeeId, AccessAllWithSearch)];

        // Unsealed context is refused with SPO1295.
        var unsealed = SpoExecutionContext.Create(b =>
        {
            b.UserId = "u-clerk";
            b.TenantId = TenantA;
            b.CurrentCompanyId = CompanyA;
            b.ActiveCompanyIds.Add(CompanyA);
        });
        var notSealed = await Assert.ThrowsAsync<SpoExecutionContextException>(
            () => snapshotProvider.GetPermissionsAsync(unsealed, exposed, CancellationToken.None).AsTask());
        Assert.Equal(SpoExecutionContextException.NotSealedCode, notSealed.Code);

        // Sealed clerk context: criteria on Read/Write -> SomeRows; unrestricted Create -> AllRows; no Delete -> Denied.
        var clerk = security.CreateContext(new SpoExternalIdentity { UserId = "u-clerk", Roles = ["Snap.Clerk", "Snap.Extra"], TenantId = TenantA, AllowedCompanyIds = [CompanyA] })
            .WithCompany(CompanyA);
        var snap = await snapshotProvider.GetPermissionsAsync(clerk, exposed, CancellationToken.None);

        var entry = Assert.Single(snap.Entities);
        Assert.Equal(employeeId, entry.Entity);
        Assert.DoesNotContain(snap.Entities, e => e.Entity == assetId);

        Assert.Equal(SpoRemoteGrant.SomeRows, entry.Read);
        Assert.Equal(SpoRemoteGrant.AllRows, entry.Create);
        Assert.Equal(SpoRemoteGrant.SomeRows, entry.Update);
        Assert.Equal(SpoRemoteGrant.Denied, entry.Delete);
        Assert.Equal(SpoRemoteGrant.SomeRows, entry.Search);

        // Protected field Salary has neither Read nor Write grant for Snap.Clerk.
        var salaryRestriction = Assert.Single(entry.ProtectedFields);
        Assert.Equal(salaryField, salaryRestriction.Field);
        Assert.True(salaryRestriction.ReadDenied);
        Assert.True(salaryRestriction.WriteDenied);

        // Named operation granted and not granted.
        Assert.Contains("employees.review", snap.Operations);
        Assert.DoesNotContain("employees.delete", snap.Operations);
        Assert.False(snap.Administrative);

        // Agrees with CanAsync and HasPermissionAsync from P1.F14.7.
        Assert.Equal(entry.Read != SpoRemoteGrant.Denied, await security.CanAsync(clerk, SpoOperations.Read, typeof(RuleEmployee)));
        Assert.Equal(entry.Create != SpoRemoteGrant.Denied, await security.CanAsync(clerk, SpoOperations.Create, typeof(RuleEmployee)));
        Assert.Equal(entry.Update != SpoRemoteGrant.Denied, await security.CanAsync(clerk, SpoOperations.Write, typeof(RuleEmployee)));
        Assert.Equal(entry.Delete != SpoRemoteGrant.Denied, await security.CanAsync(clerk, SpoOperations.Delete, typeof(RuleEmployee)));
        Assert.Equal(snap.Operations.Contains("employees.review"), await security.HasPermissionAsync(clerk, "employees.review"));
        Assert.Equal(snap.Operations.Contains("employees.delete"), await security.HasPermissionAsync(clerk, "employees.delete"));

        // Viewer has Read grant on Salary (read allowed, write denied).
        var viewer = security.CreateContext(new SpoExternalIdentity { UserId = "u-viewer", Roles = ["Snap.Viewer"], TenantId = TenantA, AllowedCompanyIds = [CompanyA] })
            .WithCompany(CompanyA);
        var viewerSnap = await snapshotProvider.GetPermissionsAsync(viewer, exposed, CancellationToken.None);
        var viewerSalary = Assert.Single(viewerSnap.Entities[0].ProtectedFields);
        Assert.False(viewerSalary.ReadDenied);
        Assert.True(viewerSalary.WriteDenied);

        // Rule change on a data role bumps SecurityVersion and ObservedSecurityVersion reflects it.
        var v1 = snap.SecurityVersion;
        Assert.Equal(v1, snapshotProvider.ObservedSecurityVersion(clerk));

        using (var sys = factory.CreateSystemObjectSpace("add delete rule", SpoTenantScope.ForTenant(TenantA)))
        {
            var extraRole = sys.CreateObject<SpoRole>();
            extraRole.Name = "Snap.Extra";
            var deleteRule = sys.CreateObject<SpoAccessRule>();
            deleteRule.Role = extraRole;
            deleteRule.EntityId = employeeId;
            deleteRule.Operations = (int)SpoOperations.Delete;
            await sys.CommitChangesAsync();
        }

        var snap2 = await snapshotProvider.GetPermissionsAsync(clerk, exposed, CancellationToken.None);
        Assert.True(snap2.SecurityVersion > v1);
        Assert.Equal(snap2.SecurityVersion, snapshotProvider.ObservedSecurityVersion(clerk));
        Assert.Equal(SpoRemoteGrant.AllRows, snap2.Entities[0].Delete);
        Assert.True(await security.CanAsync(clerk, SpoOperations.Delete, typeof(RuleEmployee)));
    }
}
