using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Conformance.Isolation;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// The security variant of the isolation matrix (card P1.F14.6, D-88, D-89, D-149): the same cells, paths and injection cases, but every ObjectSpace runs
/// under a sealed context of an external identity whose one role holds every operation on the matrix's classes. The query filter of the package is then part
/// of every statement, so a cell still sees and changes its own rows only, and the grouped company filter, the field access and the "type not granted" check
/// must not change what any path does for a context that is granted everything.
/// </summary>
public abstract class SecurityIsolationMatrixTests(ProviderFixture fixture) : IsolationMatrixTests(fixture)
{
    private const string Role = "Matrix.User";
    private const SpoOperations Everything = SpoOperations.Read | SpoOperations.Create | SpoOperations.Write | SpoOperations.Delete | SpoOperations.Restore
        | SpoOperations.Purge | SpoOperations.Navigate;

    // The package's gate does not allow the administrative number calls (SPO1176): who may administer numbers is the write gate of card P1.F14.7.
    /// <inheritdoc />
    protected override IReadOnlyCollection<string> RefusedPaths => ["SetNextNumber", "CheckNumbers", "AcceptSuppliedNumbers"];

    /// <inheritdoc />
    protected override SpoModelBuilder ConfigureModel(SpoModelBuilder builder) =>
        builder.UseSecurity(o =>
        {
            o.ExternalIdentity();
            o.Roles(r => r.Add(Role).Allow<IxDoc>(Everything).Allow<IxTag>(Everything).Allow<IxNote>(Everything));
        });

    /// <inheritdoc />
    protected override Func<int, int, ISpoExecutionContext>? CreateCellContexts(SpoModelDefinition definition, ISpoObjectSpaceFactory factory)
    {
        var security = SpoSecurity.Create(definition, factory);
        foreach (var tenant in IsolationScenario.Tenants)
            security.SeedRolesAsync(tenant).GetAwaiter().GetResult();
        return (tenant, company) => security.CreateContext(new SpoExternalIdentity
        {
            UserId = "matrix",
            TenantId = IsolationScenario.Tenants[tenant],
            Roles = [Role],
            AllowedCompanyIds = [IsolationScenario.Companies[company]],
        }).WithCompany(IsolationScenario.Companies[company]);
    }
}
