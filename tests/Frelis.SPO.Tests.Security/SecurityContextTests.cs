using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// The sealed security context and the actor id columns (card P1.F14.2, D-88, D-149, D-177) on every provider: an external identity sealed
/// with no database call, a built-in user read and sealed by <c>CreateContextAsync</c>, every other context refused at ObjectSpace creation,
/// the Guid id columns next to the "by" columns, and "my own rows" filters on both.
/// </summary>
public abstract class SecurityContextTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid TenantB = Guid.CreateVersion7();
    private static readonly Guid CompanyA = Guid.CreateVersion7();
    private static readonly Guid CompanyB = Guid.CreateVersion7();
    private static readonly Guid CompanyOther = Guid.CreateVersion7();

    private readonly RecordingTrace trace = new();

    // Card P1.F14.6: a context reads only what a rule grants, so the actors of these suites hold a role that grants the notes.
    private const string NoteRole = "Sales.User";

    private static void NoteRules(SpoSecurityOptions o) => o.Roles(r => r.Add(NoteRole).Allow<SecNote>(SpoOperations.All));

    private SpoModelBuilder Builder(SecurityCase shape, bool tenantMode = false, bool companyMode = false) =>
        SecuritySchemaCases.Builder(shape, tenantMode, companyMode, NoteRules).AddModule<SecNoteModule>();

    private ISpoObjectSpaceFactory Factory(SpoModelDefinition definition, Action<SpoDataLayerOptions>? configure = null)
    {
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            configure?.Invoke(o);
        }));
    }

    private static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory, ISpoExecutionContext context) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private static SpoExternalIdentity Ana(Guid? tenant = null, params Guid[] companies) => new()
    {
        UserId = "u-123",
        TenantId = tenant,
        Roles = ["Sales.User"],
        AllowedCompanyIds = companies,
    };

    private SchemaTableColumns NoteColumns(SpoModelBuilder builder) =>
        new(builder.Build(NewProvider()).Schema.Tables.Single(t => t.Name == "SecNote").Columns.Select(c => c.Name).ToArray());

    private sealed record SchemaTableColumns(string[] Names);

    [ConformanceFact]
    public async Task AsyncRuleChecksDisposeTheirReaderAsynchronously()
    {
        var definition = Builder(SecurityCase.External).Define();
        var disposals = new List<bool>();
        var provider = CommitFaultProvider.Wrap(NewProvider(), onDispose: disposals.Add);
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        disposals.Clear();

        Assert.Empty(await security.CheckRulesAsync(null));

        Assert.NotEmpty(disposals);
        Assert.All(disposals, async => Assert.True(async));
    }

    [ConformanceFact]
    public async Task TheBuiltInAuditAdapterSupportsSynchronousPermissionChecks()
    {
        var definition = new SpoModelBuilder().UseSecurity(options => options.ExternalIdentity()
            .Roles(roles => roles.Add("Audit.Reader").AllowOperation(SpoSecurityOperations.AuditRead))).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        var granted = security.CreateContext(new SpoExternalIdentity { UserId = "auditor", Roles = ["Audit.Reader"] });
        var denied = security.CreateContext(new SpoExternalIdentity { UserId = "member", Roles = [] });
        var adapter = Assert.IsAssignableFrom<ISpoSynchronousAuditAccess>(SpoSecurity.CreateAuditAccess(security));

        Assert.True(adapter.IsAllowed(granted, SpoAuditPermission.Read, default));
        Assert.False(adapter.IsAllowed(granted, SpoAuditPermission.Decrypt, default));
        Assert.False(adapter.IsAllowed(denied, SpoAuditPermission.Read, default));
    }

    // ---- the Guid id columns ----

    [ConformanceFact]
    public void TheIdColumnsExistOnlyWithBuiltInSecurity()
    {
        string[] ids = ["CreatedById", "ModifiedById", "DeletedById"];
        var builtIn = NoteColumns(Builder(SecurityCase.BuiltIn)).Names;
        var external = NoteColumns(Builder(SecurityCase.External)).Names;
        var plain = NoteColumns(new SpoModelBuilder().AddModule<SecNoteModule>()).Names;

        Assert.Equal(ids, builtIn.Where(ids.Contains));
        Assert.Equal(["CreatedBy", "ModifiedBy", "DeletedBy"], builtIn.Where(n => n.EndsWith("By", StringComparison.Ordinal)));
        Assert.Empty(external.Intersect(ids));
        Assert.Empty(plain.Intersect(ids));
        var table = Builder(SecurityCase.BuiltIn).Build(NewProvider()).Schema.Tables.Single(t => t.Name == "SecNote");
        Assert.All(ids, id => Assert.True(table.Columns.Single(c => c.Name == id).IsNullable));
        // The tables that have no soft delete have no DeletedById either.
        var role = Builder(SecurityCase.BuiltIn).Build(NewProvider()).Schema.Tables.Single(t => t.Name == "spo_role");
        Assert.Contains(role.Columns, c => c.Name == "CreatedById");
        Assert.DoesNotContain(role.Columns, c => c.Name is "DeletedBy" or "DeletedById");
    }

    [ConformanceFact]
    public void AModelWithoutSecurityIsUnchangedAndTakesAnApplicationContext()
    {
        var model = new SpoModelBuilder().AddModule<SecNoteModule>().Build(NewProvider());

        using (var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "plain")))
        {
            space.CreateObject<SecNote>().Title = "a";
            space.CommitChanges();
        }

        using var again = Db.OpenObjectSpace(model);
        Assert.Equal("plain", again.Query<SecNote>().Single().CreatedBy);
        Assert.Null(again.Query<SecNote>().Single().CreatedById);
    }

    [ConformanceFact]
    public async Task ACommitStampsTheTextAndTheIdOfABuiltInUser()
    {
        var definition = Builder(SecurityCase.BuiltIn).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        var (ana, anaStamp) = await SeedUserAsync(security, factory, null, "ana");
        var (bob, bobStamp) = await SeedUserAsync(security, factory, null, "bob");
        Guid noteId;
        using (var space = Open(factory, await security.CreateContextAsync(null, ana, anaStamp)))
        {
            var note = space.CreateObject<SecNote>();
            note.Title = "first";
            space.CommitChanges();
            noteId = note.Id;
            Assert.Equal(ana, note.CreatedById);
            Assert.Equal(ana, note.ModifiedById);
            Assert.Null(note.DeletedById);
        }

        using (var space = Open(factory, await security.CreateContextAsync(null, bob, bobStamp)))
        {
            var note = space.Query<SecNote>().Single();
            // The text columns stay and hold the user as text (the user's key); the id columns hold it as a Guid.
            Assert.Equal(ana.ToString("D"), note.CreatedBy);
            Assert.Equal(ana, note.CreatedById);
            note.Title = "second";
            space.CommitChanges();
        }

        using (var space = Open(factory, await security.CreateContextAsync(null, bob, bobStamp)))
        {
            var note = space.Query<SecNote>().Single();
            Assert.Equal(ana, note.CreatedById);
            Assert.Equal(bob, note.ModifiedById);
            Assert.Equal(bob.ToString("D"), note.ModifiedBy);
            space.Delete(note);
            space.CommitChanges();
        }

        using (var space = Open(factory, await security.CreateContextAsync(null, ana, anaStamp)))
        {
            var note = space.Query<SecNote>().IncludeDeleted().Where(n => n.Id == noteId).Single();
            Assert.True(note.IsDeleted);
            Assert.Equal(ana, note.CreatedById);
            Assert.Equal(bob, note.ModifiedById);
            Assert.Equal(bob, note.DeletedById);
            Assert.Equal(bob.ToString("D"), note.DeletedBy);
        }
    }

    [ConformanceFact]
    public async Task ABulkUpdateStampsTheModifiedIdToo()
    {
        var definition = Builder(SecurityCase.BuiltIn).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        var (ana, anaStamp) = await SeedUserAsync(security, factory, null, "ana");
        var (bob, bobStamp) = await SeedUserAsync(security, factory, null, "bob");
        using (var space = Open(factory, await security.CreateContextAsync(null, ana, anaStamp)))
        {
            space.CreateObject<SecNote>().Title = "a";
            space.CommitChanges();
        }

        using (var space = Open(factory, await security.CreateContextAsync(null, bob, bobStamp)))
        {
            Assert.Equal(1, space.Query<SecNote>().ExecuteUpdate(s => s.Set(n => n.Title, "changed")));
        }

        using var read = Open(factory, await security.CreateContextAsync(null, ana, anaStamp));
        var note = read.Query<SecNote>().Single();
        Assert.Equal("changed", note.Title);
        Assert.Equal(ana, note.CreatedById);
        Assert.Equal(bob, note.ModifiedById);
    }

    // ---- an external identity ----

    [ConformanceFact]
    public async Task AnExternalIdentityIsSealedWithNoDatabaseCallAndOpensAnObjectSpace()
    {
        var definition = Builder(SecurityCase.External).UseTrace(trace).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);

        var context = security.CreateContext(Ana());

        Assert.Empty(trace.Entries);
        Assert.Empty(Db.TableNames());
        Assert.Equal("u-123", context.UserId);
        Assert.Null(context.UserKey);
        Assert.Equal(["Sales.User"], context.Roles);
        Assert.False(context.IsSystem);
        Assert.False(context.TryGetItem<Guid>("spo.user_key", out _));
        await security.SeedRolesAsync(null); // onboarding: a synchronous ObjectSpace reads the roles the tenant has
        using var space = Open(factory, context);
        space.CreateObject<SecNote>().Title = "a";
        space.CommitChanges();
        Assert.Equal("u-123", space.Query<SecNote>().Single().CreatedBy);
    }

    [ConformanceFact]
    public async Task AnExternalModelHasNoIdColumnsAndTheCommitStampsTheSuppliedUserIdIntoTheTextColumns()
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        using (var space = Open(factory, security.CreateContext(Ana())))
        {
            space.CreateObject<SecNote>().Title = "a";
            space.CommitChanges();
        }

        using (var space = Open(factory, security.CreateContext(new SpoExternalIdentity { UserId = "u-456", Roles = [NoteRole] })))
        {
            var note = space.Query<SecNote>().Single();
            note.Title = "b";
            space.CommitChanges();
        }

        using var read = Open(factory, security.CreateContext(Ana()));
        var stored = read.Query<SecNote>().Single();
        Assert.Equal("u-123", stored.CreatedBy);
        Assert.Equal("u-456", stored.ModifiedBy);
        Assert.Null(stored.CreatedById);
        Assert.DoesNotContain(Db.ColumnNames("SecNote"), name => name.EndsWith("ById", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void AnExternalIdentityThatIsNotValidIsRefusedAtSealing()
    {
        var tenanted = SpoSecurity.Create(Builder(SecurityCase.External, tenantMode: true, companyMode: true).Define());
        var plain = SpoSecurity.Create(Builder(SecurityCase.External).Define());
        (ISpoSecurity Service, SpoExternalIdentity Identity)[] refused =
        [
            (plain, new SpoExternalIdentity { UserId = null }),
            (plain, new SpoExternalIdentity { UserId = "" }),
            (plain, new SpoExternalIdentity { UserId = "   " }),
            (plain, new SpoExternalIdentity { UserId = new string('x', 251) }),
            (plain, new SpoExternalIdentity { UserId = "u", Roles = ["Sales.User", " "] }),
            (plain, new SpoExternalIdentity { UserId = "u", Roles = [""] }),
            (plain, new SpoExternalIdentity { UserId = "u", TenantId = Guid.Empty }),
            (plain, new SpoExternalIdentity { UserId = "u", AllowedCompanyIds = [CompanyA] }), // no company mode
            (tenanted, new SpoExternalIdentity { UserId = "u", AllowedCompanyIds = [CompanyA] }), // tenant missing in tenant mode
            (tenanted, new SpoExternalIdentity { UserId = "u", TenantId = Guid.Empty }),
            (tenanted, new SpoExternalIdentity { UserId = "u", TenantId = TenantA, AllowedCompanyIds = [Guid.Empty] }),
        ];

        foreach (var (service, identity) in refused)
        {
            var error = Assert.Throws<SpoSecurityException>(() => service.CreateContext(identity));
            Assert.Equal(SpoSecurityException.IdentityInvalid, error.Code);
            // The message names the member and never the value.
            Assert.DoesNotContain("xxxxxxxx", error.Message, StringComparison.Ordinal);
        }

        Assert.Throws<ArgumentNullException>(() => plain.CreateContext(null!));
        // A user id of exactly 250 characters and a role the model does not know are fine.
        Assert.Equal(250, plain.CreateContext(new SpoExternalIdentity { UserId = new string('x', 250), Roles = ["Unknown.Role"] }).UserId!.Length);
    }

    [ConformanceFact]
    public void ExternalRolesAreTheSuppliedNamesAsGivenAndOrdinal()
    {
        var security = SpoSecurity.Create(Builder(SecurityCase.External).Define());

        var context = security.CreateContext(new SpoExternalIdentity { UserId = "u", Roles = ["Sales.User", "sales.user", "Admin"] });

        Assert.Equal(3, context.Roles.Count);
        Assert.Contains("Sales.User", context.Roles);
        Assert.Contains("sales.user", context.Roles);
        Assert.DoesNotContain("SALES.USER", context.Roles);
    }

    [ConformanceFact]
    public void WithCompanyAndWithActiveCompaniesValidateAgainstTheAllowedCompaniesAndKeepTheHandle()
    {
        var definition = Builder(SecurityCase.External, tenantMode: true, companyMode: true).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition);
        var context = security.CreateContext(Ana(TenantA, CompanyA, CompanyB));

        var inA = context.WithCompany(CompanyA);
        var both = inA.WithActiveCompanies([CompanyB]);

        Assert.Equal(CompanyA, inA.CurrentCompanyId);
        Assert.Equal([CompanyA], inA.ActiveCompanyIds);
        Assert.Equal(CompanyA, both.CurrentCompanyId);
        Assert.Equal(new HashSet<Guid> { CompanyA, CompanyB }, both.ActiveCompanyIds.ToHashSet());
        Assert.Equal("u-123", both.UserId);
        using (var space = Open(factory, both))
            Assert.Equal(TenantA, space.Context.TenantId);
        foreach (var attempt in new Func<SpoSecurityContext>[]
        {
            () => context.WithCompany(CompanyOther),
            () => context.WithCompany(Guid.Empty),
            () => inA.WithActiveCompanies([CompanyB, CompanyOther]),
            () => inA.WithActiveCompanies([Guid.Empty]),
        })
            Assert.Equal(SpoSecurityException.CompanyNotAllowed, Assert.Throws<SpoSecurityException>(attempt).Code);
        // Without a current company the ObjectSpace of a model with company mode is refused by the model's own rule (SPO1145).
        Assert.Equal(SpoExecutionContextException.CurrentCompanyMissingCode, Assert.Throws<SpoExecutionContextException>(() => Open(factory, context)).Code);
    }

    // ---- foreign contexts ----

    [ConformanceFact]
    public void AContextTheServiceDidNotSealIsRefusedBeforeAnyDatabaseCall()
    {
        var definition = Builder(SecurityCase.External).UseTrace(trace).Define();
        var other = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);
        var foreign = SpoSecurity.Create(other).CreateContext(Ana());
        ISpoExecutionContext[] refused =
        [
            SpoExecutionContext.Create(b => b.UserId = "u-123"),
            SpoExecutionContext.Empty,
            foreign,
            new OwnContext(),
        ];

        foreach (var context in refused)
        {
            var error = Assert.Throws<SpoExecutionContextException>(() => Open(factory, context));
            Assert.Equal(SpoExecutionContextException.NotSealedCode, error.Code);
            Assert.Equal(SpoExecutionContextKind.NotSealed, error.Kind);
        }

        // No ObjectSpace without a context either, through the factory or on the model.
        Assert.Equal("SPO1295", Assert.Throws<SpoExecutionContextException>(() => factory.CreateObjectSpace()).Code);
        Assert.Equal("SPO1295", Assert.Throws<SpoExecutionContextException>(() => factory.CreateObjectSpace(new SpoObjectSpaceOptions())).Code);
        Assert.Equal("SPO1295", Assert.Throws<SpoExecutionContextException>(() => Db.OpenObjectSpace(definition.Bind(NewProvider()), foreign)).Code);
        Assert.Empty(trace.Entries);
        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void AContextSealedForTheModelIsTakenByEveryModelBoundFromItsDefinition()
    {
        var definition = Builder(SecurityCase.External).Define();
        var context = SpoSecurity.Create(definition).CreateContext(Ana());

        using var first = Open(Factory(definition), context);
        using var second = Db.OpenObjectSpace(definition.Bind(NewProvider()), context);

        Assert.Same(context, first.Context);
        Assert.Same(context, second.Context);
    }

    [ConformanceFact]
    public void TheSystemObjectSpaceNeedsNoSealedContext()
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);

        using var system = factory.CreateSystemObjectSpace("seed roles");

        Assert.True(system.Context.IsSystem);
    }

    [ConformanceFact]
    public void ARemoteStyleContextIsRefusedWhileSecurityIsOnUntilTheMiddleTierSealsItsIdentity()
    {
        // The middle tier builds its request context with SpoExecutionContext.Create (card P1.F26.x); with security on that is refused until P1.F14.15.
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition);

        var error = Assert.Throws<SpoExecutionContextException>(() =>
            Open(factory, SpoExecutionContext.Create(b => { b.UserId = "mapped"; b.Roles.Add("Sales.User"); })));

        Assert.Equal(SpoExecutionContextException.NotSealedCode, error.Code);
    }

    private sealed class OwnContext : ISpoExecutionContext
    {
        public Guid? TenantId => null;
        public Guid? CurrentCompanyId => null;
        public IReadOnlySet<Guid> ActiveCompanyIds => new HashSet<Guid>();
        public string? UserId => "u-123";
        public IReadOnlySet<string> Roles => new HashSet<string>();
        public bool IsSystem => false;
        public long SecurityVersion => 0;
        public bool TryGetItem<T>(string key, out T? value)
        {
            value = default;
            return false;
        }
    }

    // ---- built-in users: CreateContextAsync ----

    private static async Task<(Guid Key, Guid Stamp)> SeedUserAsync(ISpoSecurity security, ISpoObjectSpaceFactory factory, Guid? tenant, string name,
        bool active = true, Guid[]? companies = null)
    {
        await security.SeedRolesAsync(tenant);
        // No user exists yet to read a context from, so the seeding is onboarding: a system ObjectSpace, as card P1.F14.4 leaves it.
        using var space = factory.CreateSystemObjectSpace("test", tenant is { } t ? SpoTenantScope.ForTenant(t) : default);
        var user = space.CreateObject<SpoUser>();
        user.UserName = name;
        user.NormalizedUserName = name.ToUpperInvariant();
        user.IsActive = active;
        user.SecurityStamp = Guid.CreateVersion7();
        foreach (var c in companies ?? [])
        {
            var row = space.CreateObject<SpoUserCompany>();
            row.User = user;
            row.Company = c;
        }
        var assignment = space.CreateObject<SpoUserRole>();
        assignment.User = user;
        assignment.Role = space.Query<SpoRole>().Single(r => r.Name == NoteRole);
        assignment.Company = Guid.Empty;
        await space.CommitChangesAsync();
        return (user.Id, user.SecurityStamp);
    }

    [ConformanceFact]
    public async Task CreateContextAsyncReadsABuiltInUserAndSealsAContextThatOpensAnObjectSpace()
    {
        var definition = Builder(SecurityCase.BuiltIn, tenantMode: true, companyMode: true).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        var (key, stamp) = await SeedUserAsync(security, factory, TenantA, "ana", companies: [CompanyA, CompanyB]);

        var context = await security.CreateContextAsync(TenantA, key, stamp, CompanyA, [CompanyB]);

        Assert.Equal(key, context.UserKey);
        Assert.Equal(key.ToString("D"), context.UserId);
        Assert.Equal(TenantA, context.TenantId);
        Assert.Equal(CompanyA, context.CurrentCompanyId);
        Assert.Equal(new HashSet<Guid> { CompanyA, CompanyB }, context.ActiveCompanyIds.ToHashSet());
        Assert.True(context.TryGetItem<Guid>("spo.user_key", out var item));
        Assert.Equal(key, item);
        Assert.False(context.TryGetItem<Guid>("another", out _));
        using var space = Open(factory, context);
        space.CreateObject<SecNote>().Title = "a";
        space.CommitChanges();
        Assert.Equal(key, space.Query<SecNote>().Single().CreatedById);
        Assert.Equal(SpoSecurityException.CompanyNotAllowed, Assert.Throws<SpoSecurityException>(() => context.WithCompany(CompanyOther)).Code);
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RequestContextReadsOnlyLiveUserStateAndCompaniesWhenEnabled(bool companyMode, bool remote)
    {
        var definition = Builder(SecurityCase.BuiltIn, companyMode: companyMode).UseTrace(trace).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        Guid[] companies = companyMode ? [CompanyA] : [];
        var (key, stamp) = await SeedUserAsync(security, factory, null, "request-user", companies: companies);
        trace.Clear();

        if (remote)
        {
            var sealedResult = await ((SecurityService)security).SealRemoteAsync(key.ToString("D"), null, [], companies, companies,
                allowEmptyCompany: false, stamp, default);
            Assert.NotNull(sealedResult.Context);
        }
        else
        {
            var context = await security.CreateContextAsync(null, key, stamp, companyMode ? CompanyA : null);
            Assert.Equal(key, context.UserKey);
        }

        var reads = trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandFinish && e.Command?.Operation == SpoTraceOperation.Query)
            .Select(static e => Assert.IsType<SpoTraceCommand>(e.Command)).ToArray();
        Assert.Equal(companyMode ? 2 : 1, reads.Length);
        Assert.DoesNotContain(reads, read => read.Sql.Contains(nameof(SpoUser.PasswordHash), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(companyMode, reads.Any(read => read.Sql.Contains("spo_user_company", StringComparison.OrdinalIgnoreCase)));

        await using (var setup = factory.CreateSystemObjectSpace("deactivate test account"))
        {
            var user = Assert.IsType<SpoUser>(await setup.GetObjectByKeyAsync<SpoUser>(key));
            await SpoSecurity.CreateUserService(definition).DeactivateAsync(setup, user);
            await setup.CommitChangesAsync();
        }
        if (remote)
        {
            var refused = await ((SecurityService)security).SealRemoteAsync(key.ToString("D"), null, [], companies, companies,
                allowEmptyCompany: false, stamp, default);
            Assert.Null(refused.Context);
        }
        else
        {
            var refused = await Assert.ThrowsAsync<SpoSecurityException>(() => security.CreateContextAsync(null, key, stamp, companyMode ? CompanyA : null));
            Assert.Equal(SpoSecurityException.ContextRefused, refused.Code);
        }
    }

    [ConformanceFact]
    public async Task CreateContextAsyncRefusesAStaleStampAnInactiveUserAnUnknownUserAndAnotherTenantsUserWithOneAnswer()
    {
        var definition = Builder(SecurityCase.BuiltIn, tenantMode: true).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        var (key, stamp) = await SeedUserAsync(security, factory, TenantA, "ana");
        var (inactive, inactiveStamp) = await SeedUserAsync(security, factory, TenantA, "off", active: false);

        var answers = new List<SpoSecurityException>();
        foreach (var attempt in new Func<Task>[]
        {
            () => security.CreateContextAsync(TenantA, key, Guid.CreateVersion7()),
            () => security.CreateContextAsync(TenantA, key, Guid.Empty),
            () => security.CreateContextAsync(TenantA, inactive, inactiveStamp),
            () => security.CreateContextAsync(TenantA, Guid.CreateVersion7(), stamp),
            () => security.CreateContextAsync(TenantA, Guid.Empty, stamp),
            () => security.CreateContextAsync(TenantB, key, stamp),
        })
            answers.Add(await Assert.ThrowsAsync<SpoSecurityException>(attempt));

        Assert.All(answers, a => Assert.Equal(SpoSecurityException.ContextRefused, a.Code));
        // One message for all of them: a caller learns nothing about which users exist.
        Assert.Single(answers.Select(a => a.Message).Distinct());
        Assert.NotNull(await security.CreateContextAsync(TenantA, key, stamp));
    }

    [ConformanceFact]
    public async Task CreateContextAsyncRefusesACompanyThatIsNotAllowedAndAMissingTenant()
    {
        var definition = Builder(SecurityCase.BuiltIn, tenantMode: true, companyMode: true).Define();
        using var factory = Factory(definition);
        var security = SpoSecurity.Create(definition, factory);
        var (key, stamp) = await SeedUserAsync(security, factory, TenantA, "ana", companies: [CompanyA]);

        var company = await Assert.ThrowsAsync<SpoSecurityException>(() => security.CreateContextAsync(TenantA, key, stamp, CompanyOther));
        var active = await Assert.ThrowsAsync<SpoSecurityException>(() => security.CreateContextAsync(TenantA, key, stamp, CompanyA, [CompanyOther]));
        var tenant = await Assert.ThrowsAsync<SpoSecurityException>(() => security.CreateContextAsync(null, key, stamp, CompanyA));

        Assert.Equal(SpoSecurityException.CompanyNotAllowed, company.Code);
        Assert.Equal(SpoSecurityException.CompanyNotAllowed, active.Code);
        Assert.Equal(SpoSecurityException.IdentityInvalid, tenant.Code);
    }

    [ConformanceFact]
    public void TheServiceOfTheOtherModeAndOfNoSecurityIsRefused()
    {
        var external = Builder(SecurityCase.External).Define();
        var builtIn = Builder(SecurityCase.BuiltIn).Define();
        using var factory = Factory(builtIn);

        Assert.Equal(SpoSecurityException.ServiceMisuse, Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(builtIn)).Code);
        Assert.Equal(SpoSecurityException.ServiceMisuse, Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(new SpoModelBuilder().AddModule<SecNoteModule>().Define())).Code);
        Assert.Equal(SpoSecurityException.ServiceMisuse,
            Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(builtIn, factory).CreateContext(new SpoExternalIdentity { UserId = "u" })).Code);
        Assert.Equal(SpoSecurityException.ServiceMisuse,
            Assert.ThrowsAsync<SpoSecurityException>(() => SpoSecurity.Create(external).CreateContextAsync(null, Guid.CreateVersion7(), Guid.CreateVersion7())).Result.Code);
    }

    private sealed class NoteItemsFilter : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == SecNote.SpoMetadata.Id && operation == SpoOperation.Read
                ? context.TryGetItem<string>("notes.title", out var title)
                    ? SpoFilter.FromLambda<SecNote>(note => note.Title == title)
                    : SpoFilter.FromLambda<SecNote>(note => note.Id == Guid.Empty)
                : null;
    }

    [ConformanceFact]
    public async Task LocalItemsUseTheValidatedCompanyScopeAndAreImmutableToTheReadHook()
    {
        var calls = 0;
        var permissions = new HashSet<string> { "read" };
        SpoSecurityContextItems? captured = null;
        var definition = SecuritySchemaCases.Builder(SecurityCase.External, tenantMode: true, companyMode: true, configure: options =>
        {
            NoteRules(options);
            options.ContextItems((context, items) =>
            {
                calls++;
                Assert.Equal(TenantA, context.TenantId);
                Assert.Equal(CompanyA, context.CurrentCompanyId);
                Assert.True(context.ActiveCompanyIds.SetEquals([CompanyA, CompanyB]));
                captured = items;
                items.SetItem("notes.title", "visible");
                items.SetItem("notes.permissions", permissions);
            });
        }).AddModule<SecNoteModule>().Define();
        using var factory = Factory(definition, o => o.UseQueryFilter(new NoteItemsFilter()));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(TenantA);
        var identity = Ana(TenantA, CompanyA, CompanyB);
        Assert.Equal(SpoSecurityException.CompanyNotAllowed,
            Assert.Throws<SpoSecurityException>(() => security.CreateContext(identity, CompanyOther)).Code);
        Assert.Equal(SpoSecurityException.CompanyNotAllowed,
            Assert.Throws<SpoSecurityException>(() => security.CreateContext(identity, CompanyA, [CompanyOther])).Code);
        Assert.Equal(0, calls);

        var issued = security.CreateContext(identity, CompanyA, [CompanyB]);
        permissions.Clear();
        Assert.True(issued.TryGetItem<IReadOnlySet<string>>("notes.permissions", out var snapshot));
        Assert.Equal("read", Assert.Single(snapshot!));
        Assert.False(issued.TryGetItem<string>("Notes.Title", out _));
        Assert.Throws<InvalidOperationException>(() => captured!.SetItem("notes.title", "changed"));
        Assert.False(issued.WithCompany(CompanyB).TryGetItem<string>("notes.title", out _));
        Assert.False(issued.WithActiveCompanies([]).TryGetItem<string>("notes.title", out _));

        using var space = Open(factory, issued);
        space.CreateObject<SecNote>().Title = "visible";
        space.CreateObject<SecNote>().Title = "hidden";
        await space.CommitChangesAsync();
        Assert.Equal("visible", Assert.Single(await space.Query<SecNote>().ToListAsync()).Title);
        Assert.Equal(1, calls);
    }

    [ConformanceTheory]
    [InlineData("reserved", SpoSecurityException.ContextItemInvalid)]
    [InlineData("wrong-type", SpoSecurityException.ContextItemInvalid)]
    [InlineData("null", SpoSecurityException.ContextItemInvalid)]
    [InlineData("set-comparer", SpoSecurityException.ContextItemInvalid)]
    [InlineData("string-budget", SpoSecurityException.ContextItemLimit)]
    [InlineData("escaped-budget", SpoSecurityException.ContextItemLimit)]
    [InlineData("set-budget", SpoSecurityException.ContextItemLimit)]
    [InlineData("item-count", SpoSecurityException.ContextItemLimit)]
    public void InvalidLocalContextItemsAreRefusedWithoutTheKeyOrValue(string scenario, string code)
    {
        const string sentinel = "context-item-sensitive-text";
        SpoSecurityContextItems? captured = null;
        var definition = SecuritySchemaCases.Builder(SecurityCase.External, configure: options =>
            options.ContextItems((_, items) =>
            {
                captured = items;
                switch (scenario)
                {
                    case "reserved": items.SetItem("SpO." + sentinel, sentinel); break;
                    case "wrong-type": items.SetItem(sentinel, new Uri("https://example.test/" + sentinel)); break;
                    case "null": items.SetItem<string?>(sentinel, null); break;
                    case "set-comparer": items.SetItem(sentinel, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sentinel }); break;
                    case "string-budget": items.SetItem(sentinel, sentinel + new string('x', 65536)); break;
                    case "escaped-budget": items.SetItem(sentinel, new string('<', 12000)); break;
                    case "set-budget": items.SetItem(sentinel, new HashSet<string> { new('x', 33000), new('y', 33000) }); break;
                    case "item-count":
                        for (var i = 0; i < 65; i++)
                            items.SetItem(sentinel + i, true);
                        break;
                }
            })).Define();
        var exception = Assert.Throws<SpoSecurityException>(() => SpoSecurity.Create(definition).CreateContext(Ana()));
        Assert.Equal(code, exception.Code);
        Assert.DoesNotContain(sentinel, exception.ToString(), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => captured!.SetItem("closed", true));
    }

    [ConformanceFact]
    public void ReplacingALocalItemReleasesItsOldByteBudget()
    {
        var definition = SecuritySchemaCases.Builder(SecurityCase.External, configure: options =>
            options.ContextItems((_, items) =>
            {
                items.SetItem("a", new string('a', 45000));
                items.SetItem("a", "small");
                items.SetItem("b", new string('b', 45000));
            })).Define();
        var context = SpoSecurity.Create(definition).CreateContext(Ana());
        Assert.True(context.TryGetItem<string>("a", out var value));
        Assert.Equal("small", value);
        Assert.True(context.TryGetItem<string>("b", out _));
    }

    [ConformanceTheory]
    [InlineData(nameof(ISpoSecurity.CheckRulesAsync))]
    [InlineData(nameof(ISpoSecurity.HasPermissionAsync))]
    [InlineData("type permission")]
    public async Task AnExternalContextDoesNotGrantPermissionsWithoutTheRuleStore(string call)
    {
        var security = SpoSecurity.Create(Builder(SecurityCase.External).Define());
        var context = security.CreateContext(Ana());

        Task Check() => call switch
        {
            nameof(ISpoSecurity.CheckRulesAsync) => security.CheckRulesAsync(null),
            nameof(ISpoSecurity.HasPermissionAsync) => security.HasPermissionAsync(context, "notes.read"),
            "type permission" => security.CanAsync(context, SpoOperations.Read, typeof(SecNote)),
            _ => throw new ArgumentOutOfRangeException(nameof(call)),
        };

        var failure = await Assert.ThrowsAsync<SpoSecurityException>(Check);

        Assert.Equal(SpoSecurityException.ServiceMisuse, failure.Code);
    }

    [ConformanceFact]
    public async Task AnExternalContextDoesNotGrantObjectPermissionsWithoutTheRuleStore()
    {
        var security = SpoSecurity.Create(Builder(SecurityCase.External).Define());
        var context = security.CreateContext(Ana());
        using var fixture = Factory(new SpoModelBuilder().AddModule<SecNoteModule>().Define());
        using var space = fixture.CreateObjectSpace();
        var note = space.CreateObject<SecNote>();

        var failure = await Assert.ThrowsAsync<SpoSecurityException>(() => security.CanAsync(context, SpoOperations.Read, note));

        Assert.Equal(SpoSecurityException.ServiceMisuse, failure.Code);
    }

    [ConformanceFact]
    public async Task AServiceRefusesToCheckANamedOperationForAnotherDefinitionsContext()
    {
        var first = SpoSecurity.Create(Builder(SecurityCase.External).Define());
        var second = SpoSecurity.Create(Builder(SecurityCase.External).Define());
        var context = second.CreateContext(Ana());

        var failure = await Assert.ThrowsAsync<SpoSecurityException>(() => first.HasPermissionAsync(context, "notes.read"));

        Assert.Equal(SpoSecurityException.ContextRefused, failure.Code);
    }

    // ---- "my own rows" filters ----

    private sealed class OwnRows(bool byKey) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName.EndsWith("SecNote", StringComparison.Ordinal)
                ? byKey
                    ? SpoFilter.FromLambda<SecNote>(n => n.CreatedById == SpoFilterContext.UserKey)
                    : SpoFilter.FromLambda<SecNote>(n => n.CreatedBy == SpoFilterContext.UserId)
                : null;
    }

    [ConformanceFact]
    public async Task ACreatedByMeFilterOnTheIdColumnRendersAParameterAndReturnsTheRightRows()
    {
        var definition = Builder(SecurityCase.BuiltIn).Define();
        using var factory = Factory(definition, o => o.UseQueryFilter(new OwnRows(byKey: true)));
        var security = SpoSecurity.Create(definition, factory);
        var (ana, anaStamp) = await SeedUserAsync(security, factory, null, "ana");
        var (bob, bobStamp) = await SeedUserAsync(security, factory, null, "bob");
        foreach (var (user, stamp, title) in new[] { (ana, anaStamp, "a1"), (ana, anaStamp, "a2"), (bob, bobStamp, "b1") })
        {
            using var space = Open(factory, await security.CreateContextAsync(null, user, stamp));
            space.CreateObject<SecNote>().Title = title;
            await space.CommitChangesAsync();
        }

        using var reader = Open(factory, await security.CreateContextAsync(null, ana, anaStamp));
        var query = reader.Query<SecNote>();
        var sql = query.ToSqlString();

        Assert.Equal(["a1", "a2"], query.OrderBy(n => n.Title).ToList().Select(n => n.Title));
        Assert.Contains("CreatedById", sql.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(ana.ToString("D"), sql.Text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(sql.Parameters);
    }

    [ConformanceFact]
    public async Task ACreatedByMeFilterOnTheUserIdTextRendersAParameterInExternalMode()
    {
        var definition = Builder(SecurityCase.External).Define();
        using var factory = Factory(definition, o => o.UseQueryFilter(new OwnRows(byKey: false)));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        foreach (var (user, title) in new[] { ("u-1", "a1"), ("u-1", "a2"), ("u-2", "b1") })
        {
            using var space = Open(factory, security.CreateContext(new SpoExternalIdentity { UserId = user, Roles = [NoteRole] }));
            space.CreateObject<SecNote>().Title = title;
            space.CommitChanges();
        }

        using var reader = Open(factory, security.CreateContext(new SpoExternalIdentity { UserId = "u-1", Roles = [NoteRole] }));
        var query = reader.Query<SecNote>();
        var sql = query.ToSqlString();

        Assert.Equal(["a1", "a2"], query.OrderBy(n => n.Title).ToList().Select(n => n.Title));
        Assert.Contains("CreatedBy", sql.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("u-1", sql.Text, StringComparison.Ordinal);
        Assert.NotEmpty(sql.Parameters);
    }

    // ---- switching security on ----

    [ConformanceFact]
    public async Task SwitchingBuiltInSecurityOnForAnExistingDatabaseScaffoldsTheAdditiveMigrationAndKeepsTheData()
    {
        static SpoModelBuilder Release1() => new SpoModelBuilder().AddModule<SecNoteModule>();
        static SpoModelBuilder Release2() => SecuritySchemaCases.Builder(SecurityCase.BuiltIn, configure: NoteRules).AddModule<SecNoteModule>();
        var first = SpoMigrationScaffolder.Scaffold(Release1().Define(), NewProvider(), null, new SpoMigrationScaffoldOptions { Version = 1, Name = "M1" });
        var second = SpoMigrationScaffolder.Scaffold(Release2().Define(), NewProvider(), first.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "M2" });
        Assert.Empty(second.Refused);
        var added = second.Operations.Where(o => o is { Kind: SpoMigrationOperationKind.AddColumn, Table: "SecNote" }).Select(o => o.Column!.Name).ToArray();
        Assert.Equal(["CreatedById", "DeletedById", "ModifiedById"], added.Order(StringComparer.Ordinal));

        var model1 = Release1().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(first, 1)]).Build(NewProvider());
        Db.ApplyMigrations(model1);
        using (var space = Db.OpenObjectSpace(model1, SpoExecutionContext.Create(b => b.UserId = "before")))
        {
            space.CreateObject<SecNote>().Title = "old";
            space.CommitChanges();
        }

        var definition2 = Release2().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(first, 1), Registration(second, 2)]).Define();
        using var factory = Factory(definition2);
        await factory.MigrateAsync();
        var security = SpoSecurity.Create(definition2, factory);
        var (key, stamp) = await SeedUserAsync(security, factory, null, "ana");
        using var after = Open(factory, await security.CreateContextAsync(null, key, stamp));
        var old = after.Query<SecNote>().Single();
        Assert.Equal("before", old.CreatedBy);
        Assert.Null(old.CreatedById);
        after.CreateObject<SecNote>().Title = "new";
        await after.CommitChangesAsync();
        Assert.Equal(key, after.Query<SecNote>().Single(n => n.Title == "new").CreatedById);
    }

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
        new("app", version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys, o.UniqueKeys),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, o.Column!),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    // ---- messages ----

    [ConformanceFact]
    public void TheNewMessagesComeInFourLanguages()
    {
        var security = SpoSecurity.Create(Builder(SecurityCase.External).Define());
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var texts = new List<string>();
            foreach (var name in new[] { "en", "de", "es", "hr" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(name);
                texts.Add(Assert.Throws<SpoSecurityException>(() => security.CreateContext(new SpoExternalIdentity())).Message);
                texts.Add(Assert.Throws<SpoExecutionContextException>(() => Open(Factory(Builder(SecurityCase.External).Define()), SpoExecutionContext.Empty)).Message);
            }

            Assert.Equal(8, texts.Distinct().Count());
            Assert.All(texts, text => Assert.Contains("SPO12", text, StringComparison.Ordinal));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }
}
