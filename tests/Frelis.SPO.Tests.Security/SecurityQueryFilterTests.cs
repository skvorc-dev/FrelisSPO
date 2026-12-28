using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// The security query filter and field access (card P1.F14.6, D-88, D-89, D-149, D-178 (1)) on every provider, in both modes: the rows each active company's
/// set grants in one statement (by company groups), a protected field granted only when every deciding company grants it, a class without a read grant refused
/// before any statement while a reference to it loads nothing, and security data that a <c>security.manage</c> holder changes without any read rule.
/// </summary>
/// <remarks>The SQL of the company groups is recorded per provider in the golden files of <see cref="SecurityFilterGolden"/>.</remarks>
public abstract class SecurityQueryFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000014a1");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000014b2");
    private const string Injection = "x'); DROP TABLE \"QfDoc\";--";

    private readonly RecordingTrace trace = new();

    private sealed class Env(SpoModelDefinition definition, ISpoObjectSpaceFactory factory, ISpoSecurity security, bool external) : IDisposable
    {
        internal SpoModelDefinition Definition { get; } = definition;

        internal ISpoObjectSpaceFactory Factory { get; } = factory;

        internal ISpoSecurity Security { get; } = security;

        internal bool External { get; } = external;

        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    // The manager reads and changes every document and its secret; the clerk reads and changes the small ones and never the secret; the reader reads only the
    // shared class. The restore roles can also read the documents’ referenced rows.
    private async Task<Env> MakeAsync(SecurityCase shape, bool audit = false, SpoAuditLevel auditLevel = SpoAuditLevel.Reads, ISpoQueryFilter? applicationFilter = null)
    {
        var builder = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.ProtectField<QfDoc>(d => d.Secret);
            o.Roles(r =>
            {
                r.Add("Qf.Manager").Allow<QfDoc>(SpoOperations.All).AllowField<QfDoc>(d => d.Secret, SpoOperations.Read | SpoOperations.Write)
                    .Allow<QfShared>(SpoOperations.Read);
                r.Add("Qf.Clerk").Allow<QfDoc>(SpoOperations.Read | SpoOperations.Write, d => d.Amount < 100).Allow<QfShared>(SpoOperations.Read, s => s.Level < 5);
                r.Add("Qf.Reader").Allow<QfShared>(SpoOperations.Read);
                r.Add("Qf.Deleter").Allow<QfDoc>(SpoOperations.Read | SpoOperations.Delete);
                r.Add("Qf.Restorer").Allow<QfDoc>(SpoOperations.Read)
                    .Allow<QfDoc>(SpoOperations.Restore, d => d.Amount < 100)
                    .Allow<QfHidden>(SpoOperations.Read);
                r.Add("Qf.RestoreWithWrite").Allow<QfDoc>(SpoOperations.Read | SpoOperations.Restore)
                    .Allow<QfDoc>(SpoOperations.Write, d => d.Amount < 100)
                    .Allow<QfHidden>(SpoOperations.Read);
                r.Add("Qf.Purger").Allow<QfDoc>(SpoOperations.Read)
                    .Allow<QfDoc>(SpoOperations.Purge, d => d.Amount < 100);
                r.Add("Qf.SecurityManager").AllowOperation("security.manage");
            });
        }).AddModule<QueryFilterModelModule>().UseCompanyMode().UseTrace(trace);
        if (audit)
            builder.UseAudit(auditLevel, a => a.NoSeals());
        var definition = builder.Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            if (applicationFilter is not null)
                o.UseQueryFilter(applicationFilter);
            if (audit)
                o.UseAuditAccess(new AuditReadAccess());
        }));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        await SeedAsync(factory);
        return new Env(definition, factory, security, shape == SecurityCase.External);
    }

    // Per company: a small and a big document, each with a hidden reference and a line; and shared rows of two levels.
    private static async Task SeedAsync(ISpoObjectSpaceFactory factory)
    {
        foreach (var (company, prefix, secret) in new[] { (CompanyA, "a", 1), (CompanyB, "b", 3) })
        {
            using var space = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([company]));
            foreach (var (size, amount) in new[] { ("small", 10), ("big", 500) })
            {
                var hidden = space.CreateObject<QfHidden>();
                hidden.Name = prefix + "-hidden-" + size;
                var doc = space.CreateObject<QfDoc>();
                doc.Title = prefix + "-" + size;
                doc.Amount = amount;
                doc.Secret = secret;
                doc.Hidden = hidden;
                var line = space.CreateObject<QfLine>();
                line.Text = prefix + "-line-" + size;
                line.Doc = doc;
                // A system ObjectSpace has no current company: each new row names its own.
                foreach (var row in new SPOLiteObject[] { hidden, doc, line })
                    space.SetCompanyOf(row, company);
            }
            await space.CommitChangesAsync();
        }
        using (var space = factory.CreateSystemObjectSpace("test"))
        {
            foreach (var (name, level) in new[] { ("low", 1), ("high", 9), (Injection, 2) })
            {
                var shared = space.CreateObject<QfShared>();
                shared.Name = name;
                shared.Level = level;
            }
            await space.CommitChangesAsync();
        }
    }

    // An actor allowed in both companies, holding the given roles in each; with an external identity the roles hold in every company (the union of both lists).
    private static async Task<SpoSecurityContext> ActorAsync(Env env, string[] rolesInA, string[] rolesInB, bool bothActive = true)
    {
        SpoSecurityContext context;
        if (env.External)
        {
            context = env.Security.CreateContext(new SpoExternalIdentity
            {
                UserId = "u-" + Guid.CreateVersion7().ToString("N"),
                Roles = [.. rolesInA.Union(rolesInB)],
                AllowedCompanyIds = [CompanyA, CompanyB],
            }).WithCompany(CompanyA);
        }
        else
        {
            Guid key, stamp;
            using (var space = env.Factory.CreateSystemObjectSpace("test"))
            {
                var user = space.CreateObject<SpoUser>();
                user.UserName = "user-" + Guid.CreateVersion7().ToString("N");
                user.IsActive = true;
                foreach (var company in new[] { CompanyA, CompanyB })
                {
                    var allowed = space.CreateObject<SpoUserCompany>();
                    allowed.User = user;
                    allowed.Company = company;
                }
                foreach (var (company, roles) in new[] { (CompanyA, rolesInA), (CompanyB, rolesInB) })
                    foreach (var role in roles)
                    {
                        var assignment = space.CreateObject<SpoUserRole>();
                        assignment.User = user;
                        assignment.Role = space.Query<SpoRole>().Single(r => r.Name == role);
                        assignment.Company = company;
                    }
                await space.CommitChangesAsync();
                (key, stamp) = (user.Id, user.SecurityStamp);
            }
            context = await env.Security.CreateContextAsync(null, key, stamp, CompanyA);
        }
        return bothActive ? context.WithActiveCompanies([CompanyB]) : context;
    }

    private static ISpoObjectSpace Open(Env env, SpoSecurityContext context) => env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private static List<string> Titles(ISpoObjectSpace space) => [.. space.Query<QfDoc>().OrderBy(d => d.Title).ToList().Select(d => d.Title)];

    private sealed class AuditReadAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(permission is SpoAuditPermission.Read or SpoAuditPermission.Decrypt);
    }

    [ConformanceTheory]
    [InlineData("Qf.Manager", true, true)]
    [InlineData("Qf.Deleter", true, false)]
    [InlineData("Qf.Clerk", false, false)]
    [InlineData("Qf.Reader", false, false)]
    [InlineData("", false, false)]
    public async Task AuditUsesTheSameClassAndFieldGrantsAsPhysicalReads(string role, bool historyVisible, bool secretVisible)
    {
        using var env = await MakeAsync(SecurityCase.External, audit: true);
        using var sys = env.Factory.CreateSystemObjectSpace("audit-gate-system", SpoTenantScope.ForCompanies([CompanyA]));
        var doc = await sys.Query<QfDoc>().SingleAsync(d => d.Title == "a-small");
        var original = Assert.Single(await sys.Audit.Query().ByEntity<QfDoc>().ByEntityKey(doc.Id.ToString("D")).IncludeValues().ToListAsync());
        using var space = Open(env, await ActorAsync(env, role.Length == 0 ? [] : [role], [], bothActive: false));
        // The audit query can be the first call on the ObjectSpace. It must see the same permission snapshot as a physical read.
        var query = space.Audit.Query().ByEntity<QfDoc>().ByEntityKey(doc.Id.ToString("D")).IncludeValues();
        var history = await query.ToListAsync();
        Assert.Equal(historyVisible ? 1L : 0L, await query.CountAsync());
        Assert.Equal(historyVisible ? 1 : 0, history.Count);
        if (role is "Qf.Manager" or "Qf.Deleter" or "Qf.Clerk")
        {
            var actual = await space.GetObjectByKeyAsync<QfDoc>(doc.Id);
            Assert.NotNull(actual);
            if (secretVisible)
                Assert.Equal(doc.Secret, actual.Secret);
            else
                Assert.Throws<SpoFieldNotGrantedException>(() => _ = actual.Secret);
        }
        else
        {
            await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.Query<QfDoc>().ToListAsync());
        }
        if (historyVisible)
        {
            var values = Assert.Single(history).Values;
            Assert.NotEqual("[denied]", Assert.Single(values, v => v.FieldNumber == 1).NewValue);
            Assert.Equal(secretVisible ? "1" : "[denied]", Assert.Single(values, v => v.FieldNumber == 3).NewValue);
            var decrypted = Assert.Single(await space.Audit.DecryptAsync([original]));
            Assert.Equal(secretVisible ? "1" : "[denied]", Assert.Single(decrypted.Values, v => v.FieldNumber == 3).NewValue);
        }
        else
        {
            Assert.Empty(await space.Audit.ReadsOfAsync<QfDoc>(doc.Id));
            await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.DecryptAsync([original]));
        }
    }

    [ConformanceFact]
    public async Task AuditAndPhysicalReadsSharePermissionChangesInstalledByCommitRecheck()
    {
        using var env = await MakeAsync(SecurityCase.External, audit: true, auditLevel: SpoAuditLevel.Values);
        const string roleName = "Qf.AuditMutable";
        using (var setup = env.Factory.CreateSystemObjectSpace("class-gate-role-setup"))
        {
            var role = setup.CreateObject<SpoRole>();
            role.Name = roleName;
            await setup.CommitChangesAsync();
            var rule = setup.CreateObject<SpoAccessRule>();
            rule.Role = role;
            rule.EntityId = QfDoc.SpoMetadata.Id.Value;
            rule.Operations = (int)(SpoOperations.Read | SpoOperations.Write);
            await setup.CommitChangesAsync();
        }
        using var reader = Open(env, await ActorAsync(env, [roleName], [], bothActive: false));
        var doc = await reader.Query<QfDoc>().SingleAsync(d => d.Title == "a-small");
        var history = reader.Audit.Query().ByEntity<QfDoc>().ByEntityKey(doc.Id.ToString("D"));
        Assert.NotEmpty(await history.ToListAsync());
        var entityId = QfDoc.SpoMetadata.Id.Value;
        using (var elsewhere = env.Factory.CreateSystemObjectSpace("class-gate-rule-change"))
        {
            var rule = await elsewhere.Query<SpoAccessRule>().SingleAsync(r => r.Role.Name == roleName && r.EntityId == entityId);
            rule.Criteria = SpoFilter.FromLambda<QfDoc>(d => d.Amount < 100).ToJson();
            await elsewhere.CommitChangesAsync();
        }
        // The new row rule still permits this tracked row. Its commit refreshes the permission snapshot and both read-decision caches.
        doc.Title = "a-small-after";
        await reader.CommitChangesAsync();
        Assert.Equal(["a-small-after"], Titles(reader));
        Assert.Empty(await history.ToListAsync());
        Assert.Equal(0L, await history.CountAsync());
    }


    [ConformanceFact]
    public async Task SecurityRolesUsersAndRulesCanCommitWithReadAuditEnabled()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn, audit: true);
        const string roleName = "Qf.ReadsHookRole";
        using (var setup = env.Factory.CreateSystemObjectSpace("audit-security-role-setup"))
        {
            var role = setup.CreateObject<SpoRole>();
            role.Name = roleName;
            await setup.CommitChangesAsync();
            var rule = setup.CreateObject<SpoAccessRule>();
            rule.Role = role;
            rule.EntityId = QfDoc.SpoMetadata.Id.Value;
            rule.Operations = (int)SpoOperations.Read;
            await setup.CommitChangesAsync();
        }
        using var space = Open(env, await ActorAsync(env, [roleName], [], bothActive: false));
        Assert.Equal(["a-big", "a-small"], Titles(space));
        using var sys = env.Factory.CreateSystemObjectSpace("audit-security-check");
        Assert.NotEmpty(await sys.Audit.Query().ByEntity<SpoRole>().ByKind(SpoAuditKind.Create).ToListAsync());
        Assert.NotEmpty(await sys.Audit.Query().ByEntity<SpoAccessRule>().ByKind(SpoAuditKind.Create).ToListAsync());
        Assert.NotEmpty(await sys.Audit.Query().ByEntity<SpoUser>().ByKind(SpoAuditKind.Create).ToListAsync());
    }

    // ---- rows by company groups ----

    [ConformanceFact]
    public async Task AManagerInOneCompanyAndAClerkInAnotherReadTheirRowsOfBothInOneStatement()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        using var space = Open(env, await ActorAsync(env, ["Qf.Manager"], ["Qf.Clerk"]));

        // Company A: every document; company B: only the small one.
        Assert.Equal(["a-big", "a-small", "b-small"], Titles(space));
        var sql = space.Query<QfDoc>().ToSqlString();
        Assert.Contains(" OR ", sql.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(CompanyA.ToString("D"), sql.Text, StringComparison.OrdinalIgnoreCase);
        // The threshold stays a parameter. A bare substring check is flaky: the random schema name can contain "100" by chance.
        Assert.DoesNotMatch(@"(?<![0-9A-Za-z_])100(?![0-9A-Za-z_])", sql.Text);
        // Updates follow the write grants: the clerk's big document in B is not the context's to change.
        Assert.Equal(2, space.Query<QfDoc>().Where(d => d.Title.StartsWith("a-")).ExecuteUpdate(s => s.Set(d => d.Hidden, (QfHidden?)null)));
        Assert.Equal(1, space.Query<QfDoc>().Where(d => d.Title.StartsWith("b-")).ExecuteUpdate(s => s.Set(d => d.Hidden, (QfHidden?)null)));
    }

    // A commit checks the write rule on the new values; a set statement cannot, so it may not set a field the rule names.
    [ConformanceFact]
    public async Task ABulkUpdateOfAFieldTheWriteRuleNamesIsRefusedAndChangesNothing()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        using var space = Open(env, await ActorAsync(env, ["Qf.Clerk"], ["Qf.Clerk"]));

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<QfDoc>().ExecuteUpdate(s => s.Set(d => d.Amount, 500)));
        Assert.Equal(SpoObjectSpaceException.BulkRefused, error.Code);
        Assert.Equal(["a-small", "b-small"], Titles(space));
        // A field the rule does not name is still changed in bulk.
        Assert.Equal(2, space.Query<QfDoc>().ExecuteUpdate(s => s.Set(d => d.Hidden, (QfHidden?)null)));
    }

    [ConformanceFact]
    public async Task ARestoreUsesItsOwnGrantAndNeedsWriteForOtherChanges()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        using (var setup = env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA, CompanyB])))
            Assert.Equal(4, setup.Query<QfDoc>().ExecuteDelete());

        var restorer = await ActorAsync(env, ["Qf.Restorer"], ["Qf.Clerk"]);
        foreach (var (title, allowed, edit) in new[]
        {
            ("a-small", false, true),
            ("a-big", false, false),
            ("b-small", false, false),
            ("a-small", true, false),
        })
        {
            using var space = Open(env, restorer);
            var doc = space.Query<QfDoc>().OnlyDeleted().Single(d => d.Title == title);
            Assert.Equal(title == "a-small", await env.Security.CanAsync(restorer, SpoOperations.Restore, doc));
            space.Restore(doc);
            if (edit)
            {
                doc.Title = "edited";
                Assert.False(await env.Security.CanAsync(restorer, SpoOperations.Restore, doc));
            }
            if (allowed)
                await space.CommitChangesAsync();
            else
                await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        }
    }

    [ConformanceFact]
    public async Task ARestoreWithEditsChecksWriteOnBothVersions()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        using (var setup = env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA])))
            Assert.Equal(2, setup.Query<QfDoc>().ExecuteDelete());

        var actor = await ActorAsync(env, ["Qf.RestoreWithWrite"], [], bothActive: false);
        foreach (var (title, amount, allowed) in new[]
        {
            ("a-big", 10, false),
            ("a-small", 500, false),
            ("a-small", 20, true),
        })
        {
            using var space = Open(env, actor);
            var doc = space.Query<QfDoc>().OnlyDeleted().Single(d => d.Title == title);
            space.Restore(doc);
            doc.Amount = amount;
            Assert.Equal(allowed, await env.Security.CanAsync(actor, SpoOperations.Restore, doc));
            if (allowed)
                await space.CommitChangesAsync();
            else
                await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        }
    }

    private sealed class RestrictApplicationWrites : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == QfDoc.SpoMetadata.ClrName && operation is SpoOperation.Update or SpoOperation.Delete
                ? SpoFilter.FromLambda<QfDoc>(d => d.Amount >= 100)
                : null;
    }

    [ConformanceFact]
    public async Task ApplicationUpdateAndDeleteFiltersStillRestrictRestoreAndPurge()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn, applicationFilter: new RestrictApplicationWrites());
        using (var setup = env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA])))
            Assert.Equal(2, setup.Query<QfDoc>().ExecuteDelete());

        var actor = await ActorAsync(env, ["Qf.Restorer", "Qf.Purger"], [], bothActive: false);
        foreach (var purge in new[] { false, true })
        {
            using var space = Open(env, actor);
            var doc = space.Query<QfDoc>().OnlyDeleted().Single(d => d.Title == "a-small");
            if (purge)
                space.Purge(doc);
            else
                space.Restore(doc);
            var error = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal(purge ? SpoWriteOperation.Purge : SpoWriteOperation.Restore, error.Operation);
            Assert.Equal(SpoAccessDeniedException.RowFilter, error.ReasonCode);
        }
        using var bulk = Open(env, actor);
        Assert.Equal(0, bulk.Query<QfDoc>().OnlyDeleted().ExecuteDelete(purge: true));
    }

    // Bulk and keyed purges are decided by the same grant.
    [ConformanceFact]
    public async Task ABulkPurgeNeedsThePurgeGrant()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        using (var space = Open(env, await ActorAsync(env, ["Qf.Deleter"], ["Qf.Deleter"])))
        {
            Assert.Equal(4, space.Query<QfDoc>().ExecuteDelete());
            var error = Assert.Throws<SpoAccessDeniedException>(() => space.Query<QfDoc>().OnlyDeleted().ExecuteDelete(purge: true));
            Assert.Equal(SpoWriteOperation.Purge, error.Operation);
        }
        using (var space = env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA, CompanyB])))
        {
            Assert.Equal(4, space.Query<QfDoc>().OnlyDeleted().Count());
            // The lines hold the documents' keys; they go first so the purge below meets no foreign key.
            space.Query<QfLine>().ExecuteDelete();
            Assert.Equal(4, space.Query<QfLine>().OnlyDeleted().ExecuteDelete(purge: true));
            var extra = space.CreateObject<QfDoc>();
            extra.Title = "a-extra";
            extra.Amount = 10;
            space.SetCompanyOf(extra, CompanyA);
            space.CommitChanges();
            space.Delete(extra);
            space.CommitChanges();
        }
        // The purge-only role grants small rows in A; Delete in B does not grant Purge.
        var purger = await ActorAsync(env, ["Qf.Purger"], ["Qf.Deleter"]);
        using (var space = Open(env, purger))
        {
            var extra = space.Query<QfDoc>().OnlyDeleted().Single(d => d.Title == "a-extra");
            Assert.True(await env.Security.CanAsync(purger, SpoOperations.Purge, extra));
            space.Purge(extra);
            await space.CommitChangesAsync();
            foreach (var title in new[] { "a-big", "b-small" })
            {
                var doc = space.Query<QfDoc>().OnlyDeleted().Single(d => d.Title == title);
                Assert.False(await env.Security.CanAsync(purger, SpoOperations.Purge, doc));
                space.Purge(doc);
                await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
                space.Rollback();
            }
            Assert.Equal(1, space.Query<QfDoc>().OnlyDeleted().ExecuteDelete(purge: true));
        }
        using (var space = env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA, CompanyB])))
            Assert.Equal(["a-big", "b-big", "b-small"], [.. space.Query<QfDoc>().OnlyDeleted().OrderBy(d => d.Title).ToList().Select(d => d.Title)]);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task TheSameRolesInEveryCompanyGiveOneGroupWithoutACompanyTerm(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using var space = Open(env, await ActorAsync(env, ["Qf.Clerk"], ["Qf.Clerk"]));

        Assert.Equal(["a-small", "b-small"], Titles(space));
        Assert.DoesNotContain(" OR ", space.Query<QfDoc>().ToSqlString().Text, StringComparison.Ordinal);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task AClassThatIsNotCompanyOwnedIsFilteredByTheCurrentCompanysSetAndValuesStayParameters(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using var space = Open(env, await ActorAsync(env, ["Qf.Clerk"], ["Qf.Manager"]));

        var rows = space.Query<QfShared>().Where(s => s.Name != "x' OR '1'='1").OrderBy(s => s.Level).ToList().Select(s => s.Name).ToList();

        // The current company is A: the clerk's rule (level below 5) decides, in both modes (an external identity holds the manager role in A too, so all rows).
        Assert.Equal(shape == SecurityCase.External ? ["low", Injection, "high"] : ["low", Injection], rows);
        Assert.DoesNotContain("1'='1", space.Query<QfShared>().Where(s => s.Name != "x' OR '1'='1").ToSqlString().Text, StringComparison.Ordinal);
    }

    // ---- protected fields ----

    [ConformanceFact]
    public async Task AFieldGrantedInOneActiveCompanyButNotInTheOtherIsNotGrantedUntilOnlyTheFirstIsActive()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);

        using (var both = Open(env, await ActorAsync(env, ["Qf.Manager"], ["Qf.Clerk"])))
        {
            var doc = both.Query<QfDoc>().Single(d => d.Title == "a-small");
            Assert.Throws<SpoFieldNotGrantedException>(() => doc.Secret);
            Assert.Equal(10, doc.Amount);
        }

        using var onlyA = Open(env, await ActorAsync(env, ["Qf.Manager"], ["Qf.Clerk"], bothActive: false));
        Assert.Equal(1, onlyA.Query<QfDoc>().Single(d => d.Title == "a-small").Secret);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task AProtectedFieldWithoutAMemberGrantIsNotGranted(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using var space = Open(env, await ActorAsync(env, ["Qf.Clerk"], ["Qf.Clerk"]));

        var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small");

        Assert.Throws<SpoFieldNotGrantedException>(() => doc.Secret);
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<QfDoc>().Where(d => d.Secret == 1).ToList());
    }

    // ---- a class without a read grant (D-178 (1)) ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task AClassWithoutAReadGrantIsRefusedBeforeAnyStatementButAReferenceToItLoadsNothing(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using var space = Open(env, await ActorAsync(env, ["Qf.Clerk"], ["Qf.Clerk"]));
        var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small"); // refreshes the permissions and opens the connection
        var before = trace.Entries.Count;

        var query = Assert.Throws<SpoAccessDeniedException>(() => space.Query<QfHidden>().ToList());
        var find = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.Query<QfLine>().CountAsync());

        Assert.Equal(before, trace.Entries.Count);
        foreach (var denied in new[] { query, find })
        {
            Assert.Equal(SpoAccessDeniedException.TypeNotGranted, denied.ReasonCode);
            Assert.Equal(SpoWriteOperation.Read, denied.Operation);
        }
        Assert.Null(doc.Hidden);
        Assert.Empty(doc.Lines);
        Assert.Null(space.Query<QfDoc>().Include(d => d.Hidden).Single(d => d.Title == "b-small").Hidden);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task AContextWithUnknownRolesReadsNothingAndIsRefusedEveryClass(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        // An external identity names a role the model does not know; a built-in user holds none.
        using var space = Open(env, await ActorAsync(env, shape == SecurityCase.External ? ["Nobody.Here"] : [], []));

        foreach (var attempt in new Func<object>[] { () => space.Query<QfDoc>().ToList(), () => space.Query<QfShared>().ToList(), () => space.Query<SpoRole>().ToList() })
            Assert.Equal(SpoAccessDeniedException.TypeNotGranted, Assert.Throws<SpoAccessDeniedException>(attempt).ReasonCode);
    }

    // ---- security data ----

    [ConformanceTheory]
    [InlineData("insert")]
    [InlineData("delete")]
    [InlineData(nameof(SpoSecuritySettings.PasswordMinimumLength))]
    [InlineData(nameof(SpoSecuritySettings.PasswordMaximumLength))]
    [InlineData(nameof(SpoSecuritySettings.PasswordRequireUppercase))]
    [InlineData(nameof(SpoSecuritySettings.PasswordRequireLowercase))]
    [InlineData(nameof(SpoSecuritySettings.PasswordRequireDigit))]
    [InlineData(nameof(SpoSecuritySettings.PasswordRequireSymbol))]
    [InlineData(nameof(SpoSecuritySettings.MfaRequirement))]
    [InlineData(nameof(SpoSecuritySettings.ExternalLoginSatisfiesMfa))]
    public async Task DelegatedSecurityManagersCannotChangeTenantSecuritySettings(string change)
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        if (change != "insert")
        {
            using var seed = env.Factory.CreateSystemObjectSpace("test settings policy");
            var settings = seed.CreateObject<SpoSecuritySettings>();
            settings.Tenant = Guid.Empty;
            settings.PasswordMinimumLength = 30;
            settings.PasswordMaximumLength = 90;
            settings.PasswordRequireUppercase = true;
            settings.PasswordRequireLowercase = true;
            settings.PasswordRequireDigit = true;
            settings.PasswordRequireSymbol = true;
            settings.MfaRequirement = SpoMfaRequirement.Off;
            settings.ExternalLoginSatisfiesMfa = false;
            await seed.CommitChangesAsync();
        }
        var managerContext = await ActorAsync(env, ["Qf.SecurityManager"], ["Qf.SecurityManager"]);
        using (var setup = env.Factory.CreateSystemObjectSpace("test delegated tenant manager"))
        {
            var user = setup.Query<SpoUser>().Single(u => u.Id == managerContext.UserKey!.Value);
            var assignment = setup.CreateObject<SpoUserRole>();
            assignment.User = user;
            assignment.Role = setup.Query<SpoRole>().Single(r => r.Name == "Qf.SecurityManager");
            assignment.Company = Guid.Empty;
            await setup.CommitChangesAsync();
            managerContext = (await env.Security.CreateContextAsync(null, user.Id, user.SecurityStamp, CompanyA)).WithActiveCompanies([CompanyB]);
        }

        using var manager = Open(env, managerContext);
        var target = change == "insert" ? manager.CreateObject<SpoSecuritySettings>() : manager.Query<SpoSecuritySettings>().Single();
        switch (change)
        {
            case "insert": target.Tenant = Guid.Empty; break;
            case "delete": manager.Delete(target); break;
            case nameof(SpoSecuritySettings.PasswordMinimumLength): target.PasswordMinimumLength = 16; break;
            case nameof(SpoSecuritySettings.PasswordMaximumLength): target.PasswordMaximumLength = 120; break;
            case nameof(SpoSecuritySettings.PasswordRequireUppercase): target.PasswordRequireUppercase = false; break;
            case nameof(SpoSecuritySettings.PasswordRequireLowercase): target.PasswordRequireLowercase = false; break;
            case nameof(SpoSecuritySettings.PasswordRequireDigit): target.PasswordRequireDigit = false; break;
            case nameof(SpoSecuritySettings.PasswordRequireSymbol): target.PasswordRequireSymbol = false; break;
            case nameof(SpoSecuritySettings.MfaRequirement): target.MfaRequirement = null; break;
            case nameof(SpoSecuritySettings.ExternalLoginSatisfiesMfa): target.ExternalLoginSatisfiesMfa = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
        var result = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => manager.CommitChangesAsync());
        Assert.Contains(result.Rejections, rejection => rejection.Code == SpoSecurityException.AdministratorRequired);
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ASecurityManagerWithoutReadRulesChangesSecurityDataAndOthersAreRefused(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);

        // The reader holds no security.manage: it may not even read the roles, and a new rule of its own is refused (SPO1306).
        using (var space = Open(env, await ActorAsync(env, ["Qf.Reader"], ["Qf.Reader"])))
        {
            Assert.Throws<SpoAccessDeniedException>(() => space.Query<SpoRole>().ToList());
            space.CreateObject<SpoRole>().Name = "Qf.Sneaky";
            var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
            Assert.Contains(SpoSecurityException.SecurityDataDenied, error.Rejections.Select(r => r.Code));
        }

        // The security manager holds no read rule at all, yet reads the security tables and changes them; its commit passes the re-check, and the next one
        // (with the raised version) too. Per D-182, changing tenant-wide roles and rules requires a tenant-wide (Guid.Empty) manage assignment.
        var managerContext = await ActorAsync(env, ["Qf.SecurityManager"], ["Qf.SecurityManager"]);
        if (shape == SecurityCase.BuiltIn)
        {
            using var setup = env.Factory.CreateSystemObjectSpace("test");
            var user = setup.Query<SpoUser>().Single(u => u.Id == managerContext.UserKey!.Value);
            var assignment = setup.CreateObject<SpoUserRole>();
            assignment.User = user;
            assignment.Role = setup.Query<SpoRole>().Single(r => r.Name == "Qf.SecurityManager");
            assignment.Company = Guid.Empty;
            await setup.CommitChangesAsync();
            managerContext = (await env.Security.CreateContextAsync(null, user.Id, user.SecurityStamp, CompanyA)).WithActiveCompanies([CompanyB]);
        }
        using var manager = Open(env, managerContext);
        var before = Version(env);
        var readerRole = manager.Query<SpoRole>().Single(r => r.Name == "Qf.Reader");
        Assert.True(await env.Security.CanAsync(managerContext, SpoOperations.Read, typeof(SpoRole)));
        Assert.True(await env.Security.CanAsync(managerContext, SpoOperations.Read, readerRole));
        var role = manager.CreateObject<SpoRole>();
        role.Name = "Qf.Data";
        var rule = manager.CreateObject<SpoAccessRule>();
        rule.Role = role;
        rule.EntityId = QfLine.SpoMetadata.Id.Value;
        rule.Operations = (int)SpoOperations.Read;
        await manager.CommitChangesAsync();
        rule.Operations = (int)(SpoOperations.Read | SpoOperations.Write);
        await manager.CommitChangesAsync();
        Assert.Equal((int)(SpoOperations.Read | SpoOperations.Write), manager.Query<SpoAccessRule>().Single(r => r.Role.Name == "Qf.Data").Operations);
        Assert.Throws<SpoAccessDeniedException>(() => manager.Query<QfDoc>().ToList());
        Assert.Equal(before + 2, Version(env));
    }

    // Card P1.F14.6b: the package reads the role graph for the cycle check without the context's own rules. Here the ObjectSpace's cached set lacks the manage
    // operation (it was granted after the ObjectSpace read its permissions), while the facts the hook judges by are current: the check must still see every edge.
    [ConformanceFact]
    public async Task AContextWhoseCachedSetLacksManageButWhoseCurrentRolesAllowItCannotCloseARoleCycle()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var actor = await ActorAsync(env, ["Qf.Reader"], ["Qf.Reader"]);
        using var space = Open(env, actor);
        Assert.Equal(2, space.Query<QfShared>().Count(s => s.Level < 5)); // the first call: the refresh, with the reader's set

        using (var elsewhere = env.Factory.CreateSystemObjectSpace("test"))
        {
            var assignment = elsewhere.CreateObject<SpoUserRole>();
            assignment.User = elsewhere.Query<SpoUser>().Single(u => u.Id == actor.UserKey!.Value);
            assignment.Role = elsewhere.Query<SpoRole>().Single(r => r.Name == "Qf.SecurityManager");
            assignment.Company = Guid.Empty;
            await elsewhere.CommitChangesAsync();
        }
        var (a, b) = (space.CreateObject<SpoRole>(), space.CreateObject<SpoRole>());
        (a.Name, b.Name) = ("Qf.DataA", "Qf.DataB");
        foreach (var (from, to) in new[] { (a, b), (b, a) })
        {
            var edge = space.CreateObject<SpoRoleImplies>();
            (edge.Role, edge.ImpliedRole) = (from, to);
        }
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Contains(SpoSecurityException.RoleCycle, error.Rejections.Select(r => r.Code));
    }

    // A second Dispose of the same elevation must not lift the read-grant check for the next read (card P1.F14.6b).
    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task ADoubleDisposeOfAnElevatedReadLeavesTheReadGrantCheckOn(SecurityCase shape)
    {
        using var env = await MakeAsync(shape);
        using var space = Open(env, await ActorAsync(env, ["Qf.Clerk"], ["Qf.Clerk"]));
        _ = space.Query<QfDoc>().Count();
        var elevated = ((SpoObjectSpace)space).Elevate();
        elevated.Dispose();
        elevated.Dispose();

        Assert.Equal(SpoAccessDeniedException.TypeNotGranted, Assert.Throws<SpoAccessDeniedException>(() => space.Query<QfHidden>().ToList()).ReasonCode);
    }

    private static long Version(Env env)
    {
        using var system = env.Factory.CreateSystemObjectSpace("test");
        return system.Query<SpoSecurityVersion>().Single().Counter;
    }

    // ---- fail-closed code protections and withheld SecurityStamp (card P1.F14.24) ----

    [ConformanceTheory]
    [InlineData(SecurityCase.External)]
    [InlineData(SecurityCase.BuiltIn)]
    public async Task CodeProtectedFieldsFailClosedWithoutSeedingAndAfterDeletingStoredRow(SecurityCase shape)
    {
        // Build a model with ProtectField on QfDoc.Secret and on base class RuleAsset.Code (inherited by RuleVehicle), WITHOUT calling SeedRolesAsync.
        var builder = new SpoModelBuilder().UseCompanyMode().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.ProtectField<QfDoc>(d => d.Secret)
                .ProtectField<RuleAsset>(a => a.Name);
        }).AddModule<QueryFilterModelModule>().AddModule<RuleModelModule>().UseTrace(trace);
        var definition = builder.Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);

        // Seed data and a data role granting Read on QfDoc and RuleAsset (covers RuleVehicle), with NO SeedRolesAsync and NO spo_protected_field rows.
        Guid userId = Guid.Empty;
        Guid stamp = Guid.Empty;
        using (var setup = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA])))
        {
            var doc = setup.CreateObject<QfDoc>();
            doc.Title = "unseeded-doc";
            doc.Amount = 10;
            doc.Secret = 42;
            setup.SetCompanyOf(doc, CompanyA);

            var vehicle = setup.CreateObject<RuleVehicle>();
            vehicle.Name = "V-001";
            vehicle.Wheels = 4;

            var role = setup.CreateObject<SpoRole>();
            role.Name = "Data.Reader";
            var docRule = setup.CreateObject<SpoAccessRule>();
            docRule.Role = role;
            docRule.EntityId = QfDoc.SpoMetadata.Id.Value;
            docRule.Operations = (int)SpoOperations.Read;
            var assetRule = setup.CreateObject<SpoAccessRule>();
            assetRule.Role = role;
            assetRule.EntityId = RuleAsset.SpoMetadata.Id.Value;
            assetRule.Operations = (int)SpoOperations.Read;

            if (shape == SecurityCase.BuiltIn)
            {
                var user = setup.CreateObject<SpoUser>();
                user.UserName = "reader";
                user.IsActive = true;
                var link = setup.CreateObject<SpoUserCompany>();
                link.User = user;
                link.Company = CompanyA;
                var assign = setup.CreateObject<SpoUserRole>();
                assign.User = user;
                assign.Role = role;
                assign.Company = CompanyA;
                await setup.CommitChangesAsync();
                userId = user.Id;
                stamp = user.SecurityStamp;
            }
            else
                await setup.CommitChangesAsync();
        }

        async Task<SpoSecurityContext> MakeContextAsync() => shape == SecurityCase.External
            ? security.CreateContext(new SpoExternalIdentity { UserId = "ext-reader", Roles = ["Data.Reader"], AllowedCompanyIds = [CompanyA] }).WithCompany(CompanyA)
            : await security.CreateContextAsync(null, userId, stamp, CompanyA);

        // Without SeedRolesAsync: sync read of code-protected field on QfDoc throws SPO1169,
        // and SecurityFieldAccess walks ancestors for RuleVehicle (derived from RuleAsset) even before refresh / without seeding.
        var fieldAccess = new SecurityFieldAccess((SecurityRealm)definition.Options.ContextAdmission!);
        var assetName = RuleAsset.SpoMetadata.Properties.Single(p => p.ClrName == nameof(RuleAsset.Name));
        using (var space = Open(new Env(definition, factory, security, shape == SecurityCase.External), await MakeContextAsync()))
        {
            Assert.Equal(SpoFieldGrant.Denied, fieldAccess.Grant(RuleVehicle.SpoMetadata, assetName, SpoOperation.Read, space.Context, space));
            var doc = space.Query<QfDoc>().Single(d => d.Title == "unseeded-doc");
            Assert.Equal("SPO1169", Assert.Throws<SpoFieldNotGrantedException>(() => _ = doc.Secret).Code);
            Assert.Equal(SpoFieldGrant.Denied, fieldAccess.Grant(RuleVehicle.SpoMetadata, assetName, SpoOperation.Read, space.Context, space));
        }

        // Now seed (creating spo_protected_field rows) and then delete all spo_protected_field rows as system:
        // code-protected fields STILL throw SPO1169 because RuleSet/EffectivePermissions union RuleModel.CodeProtectedFields.
        await security.SeedRolesAsync(null);
        using (var sys = factory.CreateSystemObjectSpace("test"))
        {
            foreach (var row in sys.Query<SpoProtectedField>().ToList())
                sys.Delete(row);
            await sys.CommitChangesAsync();
            Assert.Empty(sys.Query<SpoProtectedField>().ToList());
        }

        using (var space = Open(new Env(definition, factory, security, shape == SecurityCase.External), await MakeContextAsync()))
        {
            var doc = space.Query<QfDoc>().Single(d => d.Title == "unseeded-doc");
            Assert.Equal("SPO1169", Assert.Throws<SpoFieldNotGrantedException>(() => _ = doc.Secret).Code);
            Assert.Equal(SpoFieldGrant.Denied, fieldAccess.Grant(RuleVehicle.SpoMetadata, assetName, SpoOperation.Read, space.Context, space));
        }
    }

    [ConformanceFact]
    public async Task SpoUserSecurityStampIsWithheldFromNonSystemReads()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        Guid targetId;
        Guid targetStamp;
        SpoSecurityContext adminContext;
        using (var setup = env.Factory.CreateSystemObjectSpace("test"))
        {
            var adminRole = setup.CreateObject<SpoRole>();
            adminRole.Name = "Data.Admin";
            adminRole.IsAdministrative = true;

            var target = setup.CreateObject<SpoUser>();
            target.UserName = "victim";
            target.IsActive = true;

            var admin = setup.CreateObject<SpoUser>();
            admin.UserName = "admin-reader";
            admin.IsActive = true;
            var link = setup.CreateObject<SpoUserCompany>();
            link.User = admin;
            link.Company = CompanyA;
            var assign = setup.CreateObject<SpoUserRole>();
            assign.User = admin;
            assign.Role = adminRole;
            assign.Company = Guid.Empty;
            await setup.CommitChangesAsync();

            targetId = target.Id;
            targetStamp = target.SecurityStamp;
            adminContext = await env.Security.CreateContextAsync(null, admin.Id, admin.SecurityStamp, CompanyA);
        }

        // System ObjectSpace reads SecurityStamp normally.
        using (var sys = env.Factory.CreateSystemObjectSpace("test"))
            Assert.Equal(targetStamp, sys.GetObjectByKey<SpoUser>(targetId)!.SecurityStamp);

        // Even an Administrator on a non-system ObjectSpace has SecurityStamp withheld (SPO1169) on property read and query,
        // while still being able to update other fields (DisplayName, IsActive).
        using (var space = Open(env, adminContext))
        {
            var loaded = space.Query<SpoUser>().Single(u => u.Id == targetId);
            Assert.Equal("SPO1169", Assert.Throws<SpoFieldNotGrantedException>(() => _ = loaded.SecurityStamp).Code);
            Assert.Equal("SPO1169", Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<SpoUser>().Where(u => u.SecurityStamp == targetStamp).ToList()).Code);

            var realm = (SecurityRealm)env.Definition.Options.ContextAdmission!;
            var fieldAccess = new SecurityFieldAccess(realm);
            var queryFilter = new SecurityQueryFilter(realm);
            var challengeType = SpoSecurityChallenge.SpoMetadata;
            foreach (var name in new[] { nameof(SpoSecurityChallenge.TokenHash), nameof(SpoSecurityChallenge.SecurityStamp), nameof(SpoSecurityChallenge.PasskeyOptionsJson), nameof(SpoSecurityChallenge.SourceBucketHash) })
            {
                var field = challengeType.Properties.Single(p => p.ClrName == name);
                Assert.True(field.ExportExclude);
                Assert.Equal(Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Exclude, field.AuditTreatment);
                Assert.Equal(SpoFieldGrant.Denied, fieldAccess.Grant(challengeType, field, SpoOperation.Read, space.Context, space));
            }
            Assert.False(queryFilter.GrantsRead(challengeType, space.Context, space));
            Assert.False(queryFilter.GrantsRead(SpoUserState.SpoMetadata, space.Context, space));
            foreach (var (type, names) in new[]
            {
                (SpoLoginState.SpoMetadata, new[] { nameof(SpoLoginState.KeyId), nameof(SpoLoginState.EncryptedSecret), nameof(SpoLoginState.EnrollmentStamp) }),
                (SpoRecoveryCode.SpoMetadata, new[] { nameof(SpoRecoveryCode.KeyId), nameof(SpoRecoveryCode.Digest) }),
                (SpoPasskey.SpoMetadata, new[] { nameof(SpoPasskey.CredentialDigest), nameof(SpoPasskey.CredentialId), nameof(SpoPasskey.PublicKey) }),
            })
            {
                Assert.False(queryFilter.GrantsRead(type, space.Context, space));
                foreach (var name in names)
                {
                    var field = type.Properties.Single(p => p.ClrName == name);
                    Assert.True(field.ExportExclude);
                    Assert.Equal(Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Exclude, field.AuditTreatment);
                    Assert.Equal(SpoFieldGrant.Denied, fieldAccess.Grant(type, field, SpoOperation.Read, space.Context, space));
                }
            }
            foreach (var name in new[] { nameof(SpoUserLogin.Provider), nameof(SpoUserLogin.SubjectId), nameof(SpoUserLogin.IdentityKey) })
            {
                var field = SpoUserLogin.SpoMetadata.Properties.Single(p => p.ClrName == name);
                Assert.True(field.ExportExclude);
                Assert.Equal(Frelis.SPO.Abstractions.Audit.SpoAuditTreatment.Exclude, field.AuditTreatment);
                Assert.Equal(SpoFieldGrant.Denied, fieldAccess.Grant(SpoUserLogin.SpoMetadata, field, SpoOperation.Read, space.Context, space));
            }

            loaded.MustChangePassword = true;
            var refusal = await Record.ExceptionAsync(() => space.CommitChangesAsync());
            if (refusal is SpoCommitRejectedException rejected)
                Assert.Contains(rejected.Rejections, item => item.Code == SpoSecurityException.SecurityDataDenied);
            else
                Assert.Equal(SpoSecurityException.SecurityDataDenied, Assert.IsType<SpoAccessDeniedException>(refusal).ReasonCode);
            space.Rollback();

            loaded.DisplayName = "Renamed";
            loaded.IsActive = false;
            await space.CommitChangesAsync();
        }

        using (var sys = env.Factory.CreateSystemObjectSpace("test"))
        {
            var updated = sys.GetObjectByKey<SpoUser>(targetId)!;
            Assert.Equal("Renamed", updated.DisplayName);
            Assert.False(updated.IsActive);
            Assert.NotEqual(targetStamp, updated.SecurityStamp);
        }
    }
}
