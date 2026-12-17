using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// The security tables of <c>UseSecurity</c> (card P1.F14.1, D-89, D-149, D-176) on every provider: the tables of each mode, the empty-key rows
/// of the settings and the version, the company rule of the user tables, replay equals create, the application's user class, the activation
/// errors, and that a model without security has no trace of the package.
/// </summary>
public abstract class SecuritySchemaTests(ProviderFixture fixture) : ConformanceTests(fixture), IDisposable
{
    private readonly List<IDisposable> factories = [];

    /// <summary>Disposes the data layers the system ObjectSpaces of this suite came from, then the database.</summary>
    public new void Dispose()
    {
        foreach (var factory in factories)
            factory.Dispose();
        base.Dispose();
        GC.SuppressFinalize(this);
    }

    // Security data is changed by an administrative role or an audited system ObjectSpace (card P1.F14.4): the suites that write rows to look at their
    // columns use the system ObjectSpace, as onboarding does.
    private ISpoObjectSpace OpenSystem(SpoModel model, Guid? tenant = null)
    {
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(model.Definition!, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        factories.Add(factory);
        return factory.CreateSystemObjectSpace("test", tenant is { } t ? SpoTenantScope.ForTenant(t) : default);
    }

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

    private static readonly SecurityCase[] Shapes = [SecurityCase.External, SecurityCase.BuiltIn];

    private static string[] TablesOf(SecurityCase shape) =>
        shape == SecurityCase.External ? SecuritySchemaCases.RuleTables : [.. SecuritySchemaCases.RuleTables, .. SecuritySchemaCases.UserTables];

    private SpoModel Build(SecurityCase shape, bool tenantMode = false, bool companyMode = false) =>
        SecuritySchemaCases.Builder(shape, tenantMode, companyMode).Build(NewProvider());

    // Card P1.F14.2: with security on an ObjectSpace takes only a sealed context, so even these suites seal theirs.
    private ISpoObjectSpace Open(SpoModel model, Guid? tenant = null, Guid? company = null) =>
        model.Definition!.Options.ContextAdmission is null ? Db.OpenObjectSpace(model) : Db.OpenObjectSpace(model, TestContexts.Seal(model, tenant, company));

    private SpoScaffoldResult Scaffold(SpoModelBuilder builder, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous, new SpoScaffoldOptions { Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration Registration(SpoScaffoldResult result, long version) =>
        new("app", version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    private SpoModel Migrating(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    private void ReplayMatchesModel(SpoModel model) =>
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);

    [ConformanceFact]
    public void ExternalIdentityHasTheRuleTablesOnly()
    {
        var names = Build(SecurityCase.External).Schema.Tables.Select(t => t.Name).ToArray();

        Assert.Equal(SecuritySchemaCases.RuleTables, names);
        Assert.DoesNotContain(names, name => name.StartsWith("spo_user", StringComparison.Ordinal));
        Assert.Empty(names.Intersect(SecuritySchemaCases.SignInTables));
    }

    [ConformanceFact]
    public void BuiltInUsersAddTheUserTablesAndNoSignInTableBeforeAlpha5()
    {
        var names = Build(SecurityCase.BuiltIn).Schema.Tables.Select(t => t.Name).ToArray();

        Assert.Equal(TablesOf(SecurityCase.BuiltIn).Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        Assert.Empty(names.Intersect(SecuritySchemaCases.SignInTables));
        var user = Build(SecurityCase.BuiltIn).Schema.Tables.Single(t => t.Name == "spo_user");
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "Version", "CreatedBy", "ModifiedBy", "CreatedById", "ModifiedById", "UserName", "NormalizedUserName", "DisplayName", "IsActive", "SecurityStamp"],
            user.Columns.Select(c => c.Name));
        Assert.DoesNotContain(user.Columns, c => c.Name.Contains("Password", StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public void TheTableNamesTakeTheApplicationPrefix()
    {
        var model = SecuritySchemaCases.Builder(SecurityCase.BuiltIn).UseTablePrefix("app_").Build(NewProvider());
        using (Open(model))
        {
        }

        var created = Db.TableNames();
        foreach (var table in TablesOf(SecurityCase.BuiltIn))
            Assert.Contains("app_" + table, created);
    }

    [ConformanceFact]
    public void ExternalIdentityTablesAreCreatedAndCheckedAndHaveNoUserTable()
    {
        using (Open(Build(SecurityCase.External)))
        {
        }

        var created = Db.TableNames();
        Assert.Subset(created.ToHashSet(), SecuritySchemaCases.RuleTables.ToHashSet());
        Assert.Empty(created.Intersect(SecuritySchemaCases.UserTables));
        Assert.Empty(created.Intersect(SecuritySchemaCases.SignInTables));
        using (Open(SecuritySchemaCases.Builder(SecurityCase.External).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())))
        {
        }
    }

    [ConformanceFact]
    public void ABuiltInModelIsCreatedAndChecked()
    {
        using (Open(Build(SecurityCase.BuiltIn)))
        {
        }

        Assert.Subset(Db.TableNames().ToHashSet(), TablesOf(SecurityCase.BuiltIn).ToHashSet());
        using (Open(SecuritySchemaCases.Builder(SecurityCase.BuiltIn).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())))
        {
        }
    }

    [ConformanceFact]
    public void AModelWithoutSecurityHasNoSecurityTableAndTheTestAssemblyOfTheConformanceSuiteDoesNotReferenceThePackage()
    {
        var model = new SpoModelBuilder().AddModule<SecPlainModule>().Build(NewProvider());

        Assert.Equal(["SecPlainNote"], model.Schema.Tables.Select(t => t.Name));
        Assert.DoesNotContain(typeof(ConformanceTests).Assembly.GetReferencedAssemblies(), a => a.Name == "Frelis.SPO.Security");
        Assert.DoesNotContain(typeof(SpoModelBuilder).Assembly.GetReferencedAssemblies(), a => a.Name == "Frelis.SPO.Security");
        using (Open(model))
        {
        }

        Assert.DoesNotContain(Db.TableNames(), name => name.StartsWith("spo_role", StringComparison.Ordinal) || name.StartsWith("spo_user", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void TenantModeLeadsEveryTableAndItsKeyWithTheTenantColumn()
    {
        foreach (var shape in Shapes)
        {
            var model = Build(shape, tenantMode: true, companyMode: true);

            Assert.Equal(TablesOf(shape).Order(StringComparer.Ordinal), model.Schema.Tables.Select(t => t.Name).Order(StringComparer.Ordinal));
            foreach (var table in model.Schema.Tables)
            {
                Assert.Equal("TenantId", table.Columns[0].Name);
                Assert.Equal(["TenantId", "Id"], table.PrimaryKey);
            }
        }
    }

    [ConformanceFact]
    public void WithoutTenantModeTheSettingsAndTheVersionHaveOneRowWithTheEmptyTenantValue()
    {
        using var space = OpenSystem(Build(SecurityCase.External));
        var version = space.CreateObject<SpoSecurityVersion>();
        version.Tenant = Guid.Empty;
        version.Counter = 1;
        space.CreateObject<SpoSecuritySettings>().Tenant = Guid.Empty;
        space.CommitChanges();

        Assert.Equal(Guid.Empty, space.Query<SpoSecurityVersion>().Single().Tenant);
        Assert.Equal(Guid.Empty, space.Query<SpoSecuritySettings>().Single().Tenant);

        // A second row for the same tenant value is refused by the database.
        space.CreateObject<SpoSecurityVersion>().Tenant = Guid.Empty;
        Assert.ThrowsAny<Exception>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public void WithTenantModeEachTenantHasItsOwnSettingsAndVersionRow()
    {
        var model = Build(SecurityCase.External, tenantMode: true);
        Guid[] tenants = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        foreach (var tenant in tenants)
        {
            using var space = OpenSystem(model, tenant);
            var version = space.CreateObject<SpoSecurityVersion>();
            version.Tenant = tenant;
            version.Counter = 1;
            space.CreateObject<SpoSecuritySettings>().Tenant = tenant;
            space.CommitChanges();
        }

        foreach (var tenant in tenants)
        {
            // Card P1.F14.6: a context reads security rows only through a rule; what the storage holds per tenant is the system ObjectSpace's view.
            using var space = OpenSystem(model, tenant);
            Assert.Equal(tenant, space.Query<SpoSecurityVersion>().Single().Tenant);
            Assert.Equal(tenant, space.Query<SpoSecuritySettings>().Single().Tenant);
        }
    }

    [ConformanceFact]
    public void WithoutCompanyModeACompanyValueOfTheUserTablesIsRejectedAndTheEmptyKeyIsAccepted()
    {
        using var space = OpenSystem(Build(SecurityCase.BuiltIn));
        var role = space.CreateObject<SpoRole>();
        role.Name = "Sales.User";
        var user = space.CreateObject<SpoUser>();
        user.UserName = "ana";
        user.NormalizedUserName = "ANA";
        user.IsActive = true;
        user.SecurityStamp = Guid.CreateVersion7();
        var companies = space.CreateObject<SpoUserCompany>();
        companies.User = user;
        companies.Company = Guid.CreateVersion7();
        var assignment = space.CreateObject<SpoUserRole>();
        assignment.User = user;
        assignment.Role = role;
        assignment.Company = Guid.CreateVersion7();

        var error = Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());

        Assert.Equal([SpoSecurityException.CompanyWithoutCompanyMode, SpoSecurityException.CompanyWithoutCompanyMode], error.Rejections.Select(r => r.Code));
        Assert.Equal(["Company", "Company"], error.Rejections.Select(r => r.PropertyName));

        companies.Company = Guid.Empty;
        assignment.Company = Guid.Empty;
        space.CommitChanges();
        Assert.Equal(1, space.Query<SpoUserRole>().Count());
    }

    [ConformanceFact]
    public void WithCompanyModeACompanyValueIsAccepted()
    {
        using var space = OpenSystem(Build(SecurityCase.BuiltIn, companyMode: true));
        var user = space.CreateObject<SpoUser>();
        user.UserName = "ana";
        user.NormalizedUserName = "ANA";
        user.SecurityStamp = Guid.CreateVersion7();
        var companies = space.CreateObject<SpoUserCompany>();
        companies.User = user;
        companies.Company = Guid.CreateVersion7();

        space.CommitChanges();

        Assert.NotEqual(Guid.Empty, space.Query<SpoUserCompany>().Single().Company);
    }

    [ConformanceFact]
    public void AnApplicationUserClassIsRowsOfTheUserTableWithItsOwnColumn()
    {
        var builder = new SpoModelBuilder().UseSecurity(o => o.UserType<AppUser>()).AddModule<AppUserModule>();
        var model = builder.Build(NewProvider());

        var user = model.Schema.Tables.Single(t => t.Name == "spo_user");
        Assert.Contains(user.Columns, c => c.Name == "Department" && c.IsNullable);
        using var space = OpenSystem(model);
        var ana = space.CreateObject<AppUser>();
        ana.UserName = "ana";
        ana.NormalizedUserName = "ANA";
        ana.Department = "Sales";
        ana.SecurityStamp = Guid.CreateVersion7();
        space.CommitChanges();

        Assert.Equal("Sales", space.Query<AppUser>().Single().Department);
    }

    [ConformanceFact]
    public async Task SubjectExportOmitsTheInternalSecurityStamp()
    {
        var model = new SpoModelBuilder().UseSecurity(o => o.UserType<ExportableUser>()).AddModule<ExportableUserModule>()
            .UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals()).Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<ExportableUser>();
        user.UserName = "export-user";
        await space.CommitChangesAsync();

        var export = await space.PersonalData.ExportSubjectAsync<ExportableUser>(new SpoKeyValue(user.Id));
        using var stream = new MemoryStream();
        await export.WriteJsonAsync(stream);
        var json = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("export-user", json, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(SpoUser.SecurityStamp), json, StringComparison.Ordinal);
        Assert.DoesNotContain(user.SecurityStamp.ToString("D"), json, StringComparison.OrdinalIgnoreCase);

        var entries = await space.Audit.Query().ByEntity<ExportableUser>().IncludeValues().ToListAsync();
        var stampValue = Assert.Single(entries.SelectMany(entry => entry.Values), value => value.FieldNumber == 5);
        Assert.Equal(SpoAuditTreatment.Exclude, stampValue.Treatment);
        Assert.Equal("[excluded]", stampValue.NewValue);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ComplexSecretExclusionsCoverEveryMember(bool checkExport)
    {
        var model = new SpoModelBuilder().UseSecurity(o => o.UserType<ExportableUser>()).AddModule<ExportableUserModule>()
            .UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals()).Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<ExportableUser>();
        user.UserName = "complex-export-user";
        user.RecoverySecret = new SecuritySecretValue("synthetic-field-one", "synthetic-field-two", "synthetic-field-three");
        await space.CommitChangesAsync();

        if (checkExport)
        {
            var export = await space.PersonalData.ExportSubjectAsync<ExportableUser>(new SpoKeyValue(user.Id));
            using var stream = new MemoryStream();
            await export.WriteJsonAsync(stream);
            var json = System.Text.Encoding.UTF8.GetString(stream.ToArray());
            Assert.Contains("complex-export-user", json, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-", json, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(ExportableUser.RecoverySecret), json, StringComparison.Ordinal);
            return;
        }

        var entries = await space.Audit.Query().ByEntity<ExportableUser>().IncludeValues().ToListAsync();
        var members = entries.SelectMany(entry => entry.Values)
            .Where(value => value.FieldName.StartsWith(nameof(ExportableUser.RecoverySecret) + ".", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, members.Length);
        Assert.All(members, member =>
        {
            Assert.Equal(SpoAuditTreatment.Exclude, member.Treatment);
            Assert.Equal("[excluded]", member.NewValue);
        });
    }

    [ConformanceFact]
    public void ExternalIdentityWithAUserTypeIsAnActivationErrorInEitherOrder()
    {
        var first = Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity().UserType<AppUser>()));
        var second = Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.UserType<AppUser>().ExternalIdentity()));

        Assert.Equal(SpoSecurityException.ExternalIdentityWithBuiltInOption, first.Code);
        Assert.Equal("SPO1291", second.Code);
        Assert.Contains("UserType<AppUser>()", first.Message, StringComparison.Ordinal);
        Assert.Contains("ExternalIdentity()", first.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void UseSecurityTwiceAndTwoUserTypesAreActivationErrors()
    {
        var builder = new SpoModelBuilder().UseSecurity(_ => { });
        var twice = Assert.Throws<SpoSecurityException>(() => builder.UseSecurity(o => o.ExternalIdentity()));
        var two = Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.UserType<AppUser>().UserType<OtherUser>()));

        Assert.Equal(SpoSecurityException.AlreadyConfigured, twice.Code);
        Assert.Equal(SpoSecurityException.UserTypeConflict, two.Code);
        Assert.Contains("AppUser", two.Message, StringComparison.Ordinal);
        Assert.Contains("OtherUser", two.Message, StringComparison.Ordinal);
        // The same class twice is the same choice.
        _ = new SpoModelBuilder().UseSecurity(o => o.UserType<AppUser>().UserType<AppUser>());
    }

    [ConformanceFact]
    public void TheMessagesComeInFourLanguages()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var texts = new List<string>();
            foreach (var name in new[] { "en", "de", "es", "hr" })
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(name);
                texts.Add(Assert.Throws<SpoSecurityException>(() => new SpoModelBuilder().UseSecurity(o => o.ExternalIdentity().UserType<AppUser>())).Message);
            }

            Assert.Equal(4, texts.Distinct().Count());
            Assert.All(texts, text => Assert.Contains("UserType<AppUser>()", text, StringComparison.Ordinal));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }

    [ConformanceFact]
    public void TheSecurityTablesOfEachShapeReplayToTheModel()
    {
        var create = Scaffold(SecuritySchemaCases.Builder(SecurityCase.External), null, 1);

        ReplayMatchesModel(Migrating(SecuritySchemaCases.Builder(SecurityCase.External), Registration(create, 1)));
        Assert.False(Scaffold(SecuritySchemaCases.Builder(SecurityCase.External), create.Snapshot, 2).HasChanges);
    }

    [ConformanceFact]
    public void TheBuiltInSecurityTablesReplayToTheModel()
    {
        var create = Scaffold(SecuritySchemaCases.Builder(SecurityCase.BuiltIn), null, 1);

        ReplayMatchesModel(Migrating(SecuritySchemaCases.Builder(SecurityCase.BuiltIn), Registration(create, 1)));
        Assert.False(Scaffold(SecuritySchemaCases.Builder(SecurityCase.BuiltIn), create.Snapshot, 2).HasChanges);
    }

    [ConformanceFact]
    public void AnApplicationUserClassAddsItsColumnsThroughTheApplicationsStreamAndReplaysToTheModel()
    {
        static SpoModelBuilder Release2() => new SpoModelBuilder().UseSecurity(o => o.UserType<AppUser>()).AddModule<AppUserModule>();
        var first = Scaffold(SecuritySchemaCases.Builder(SecurityCase.BuiltIn), null, 1);
        var second = Scaffold(Release2(), first.Snapshot, 2);

        Assert.Contains(second.Operations, o => o is { Kind: SpoMigrationOperationKind.AddColumn, Table: "spo_user", Column.Name: "Department" });
        Assert.Contains(second.Operations, o => o is { Kind: SpoMigrationOperationKind.AddColumn, Table: "spo_user", Column.Name: "spo_type" });
        Assert.DoesNotContain(second.Operations, o => o.Table is not "spo_user");

        ReplayMatchesModel(Migrating(Release2(), Registration(first, 1), Registration(second, 2)));
    }

    [ConformanceFact]
    public void ADatabaseWithUsersTakesTheApplicationsUserClassByMigration()
    {
        static SpoModelBuilder Release2() => new SpoModelBuilder().UseSecurity(o => o.UserType<AppUser>()).AddModule<AppUserModule>();
        var first = Scaffold(SecuritySchemaCases.Builder(SecurityCase.BuiltIn), null, 1);
        var model1 = Migrating(SecuritySchemaCases.Builder(SecurityCase.BuiltIn), Registration(first, 1));
        Db.ApplyMigrations(model1);
        using (var space = OpenSystem(model1))
        {
            var ana = space.CreateObject<SpoUser>();
            ana.UserName = "ana";
            ana.NormalizedUserName = "ANA";
            ana.SecurityStamp = Guid.CreateVersion7();
            space.CommitChanges();
        }

        var second = Scaffold(Release2(), first.Snapshot, 2);
        var model2 = Migrating(Release2(), Registration(first, 1), Registration(second, 2));
        Db.ApplyMigrations(model2);

        using var after = OpenSystem(model2);
        Assert.Equal("ANA", after.Query<SpoUser>().Single().NormalizedUserName);
    }
}
