using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Security.Passwords;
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

    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations, bool legacyWithoutCredentials = false, bool legacyWithoutUserService = false, bool legacyWithoutSignIn = false, bool legacyWithoutMfa = false) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                if ((legacyWithoutUserService && o.Table == "spo_user_login") || (legacyWithoutSignIn && IsSignInTable(o.Table))
                    || (legacyWithoutMfa && IsMfaTable(o.Table)))
                    continue;
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns.Where(column =>
                        (!legacyWithoutCredentials || !IsNewPasswordColumn(o.Table, column.Name))
                        && (!legacyWithoutUserService || o.Table != "spo_user" || column.Name != "IsLocked")
                        && (!legacyWithoutMfa || !IsMfaColumn(o.Table, column.Name))).ToArray(),
                        o.KeyColumns, o.ForeignKeys, o.UniqueKeys),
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

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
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
    public void BuiltInUsersHavePasswordAndLockColumnsAndExternalLoginTable()
    {
        var names = Build(SecurityCase.BuiltIn).Schema.Tables.Select(t => t.Name).ToArray();

        Assert.Equal(TablesOf(SecurityCase.BuiltIn).Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        Assert.All(SecuritySchemaCases.SignInTables, table => Assert.Contains(table, names));
        var user = Build(SecurityCase.BuiltIn).Schema.Tables.Single(t => t.Name == "spo_user");
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "Version", "CreatedBy", "ModifiedBy", "CreatedById", "ModifiedById", "UserName", "NormalizedUserName", "DisplayName", "IsActive", "SecurityStamp", "PasswordHash", "MustChangePassword", "IsLocked"],
            user.Columns.Select(c => c.Name));
        Assert.True(user.Columns.Single(c => c.Name == "PasswordHash").IsNullable);
        Assert.True(user.Columns.Single(c => c.Name == "MustChangePassword").IsNullable);
    }

    private static bool IsNewPasswordColumn(string table, string column) => table switch
    {
        "spo_user" => column is "PasswordHash" or "MustChangePassword",
        "spo_security_settings" => column.StartsWith("Password", StringComparison.Ordinal),
        _ => false,
    };

    [ConformanceFact]
    public void AddingPasswordStorageScaffoldsAndReplaysOnlyAdditiveColumns()
    {
        static SpoModelBuilder Builder() => new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, _ => { });
        var create = Scaffold(Builder(), null, 1);
        var previous = JsonNode.Parse(create.Snapshot)!.AsObject();
        foreach (var item in previous["entities"]!.AsArray())
        {
            var table = item!["table"]!.GetValue<string>();
            var fields = item["fields"]!.AsArray();
            for (var index = fields.Count - 1; index >= 0; index--)
                if (IsNewPasswordColumn(table, fields[index]!["column"]!.GetValue<string>()))
                    fields.RemoveAt(index);
        }
        var update = Scaffold(Builder(), previous.ToJsonString(), 2);

        Assert.Equal(8, update.Operations.Count);
        Assert.All(update.Operations, operation =>
        {
            Assert.Equal(SpoMigrationOperationKind.AddColumn, operation.Kind);
            Assert.True(IsNewPasswordColumn(operation.Table, operation.Column!.Name));
        });
        Assert.False(update.LosesData);
        var legacy = new SpoMigrationRegistration("app", 1, "M1", new Replay(create.Operations, legacyWithoutCredentials: true), null, false);
        ReplayMatchesModel(Migrating(Builder(), legacy, Registration(update, 2)));
    }

    [ConformanceFact]
    public void AddingUserAdministrationScaffoldsAndReplaysOnlyTheLockColumnAndLoginTable()
    {
        static SpoModelBuilder Builder() => new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, _ => { });
        var create = Scaffold(Builder(), null, 1);
        var previous = JsonNode.Parse(create.Snapshot)!.AsObject();
        var entities = previous["entities"]!.AsArray();
        entities.Remove(entities.Single(entity => entity!["table"]!.GetValue<string>() == "spo_user_login"));
        var user = entities.Single(entity => entity!["table"]!.GetValue<string>() == "spo_user")!;
        var fields = user["fields"]!.AsArray();
        fields.Remove(fields.Single(field => field!["column"]!.GetValue<string>() == "IsLocked"));
        var update = Scaffold(Builder(), previous.ToJsonString(), 2);

        var lockColumn = Assert.Single(update.Operations, operation => operation.Table == "spo_user");
        Assert.Equal(SpoMigrationOperationKind.AddColumn, lockColumn.Kind);
        Assert.Equal("IsLocked", lockColumn.Column!.Name);
        Assert.True(lockColumn.Column.IsNullable);
        Assert.Contains(update.Operations, operation => operation.Table == "spo_user_login" && operation.Kind == SpoMigrationOperationKind.CreateTable);
        Assert.All(update.Operations, operation => Assert.Contains(operation.Table, new[] { "spo_user", "spo_user_login" }));
        Assert.False(update.LosesData);
        var legacy = new SpoMigrationRegistration("app", 1, "M1", new Replay(create.Operations, legacyWithoutUserService: true), null, false);
        ReplayMatchesModel(Migrating(Builder(), legacy, Registration(update, 2)));
    }

    private static bool IsSignInTable(string table) => table is "spo_user_state" or "spo_security_challenge" or "spo_passkey";

    [ConformanceFact]
    public void TheSignInUpdateReplaysTheStateChallengeAndPasskeyTables()
    {
        static SpoModelBuilder Builder() => new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, _ => { });
        var create = Scaffold(Builder(), null, 1);
        var previous = JsonNode.Parse(create.Snapshot)!.AsObject();
        var entities = previous["entities"]!.AsArray();
        for (var index = entities.Count - 1; index >= 0; index--)
            if (IsSignInTable(entities[index]!["table"]!.GetValue<string>()))
                entities.RemoveAt(index);
        var update = Scaffold(Builder(), previous.ToJsonString(), 2);

        Assert.All(update.Operations, operation => Assert.True(IsSignInTable(operation.Table)));
        Assert.Equal(3, update.Operations.Count(operation => operation.Kind == SpoMigrationOperationKind.CreateTable));
        var challenges = Assert.Single(update.Operations, operation =>
            operation.Table == "spo_security_challenge" && operation.Kind == SpoMigrationOperationKind.CreateTable);
        Assert.True(Assert.Single(challenges.Columns, column => column.Name == "User").IsNullable);
        Assert.False(update.LosesData);
        var legacy = new SpoMigrationRegistration("app", 1, "M1", new Replay(create.Operations, legacyWithoutSignIn: true), null, false);
        ReplayMatchesModel(Migrating(Builder(), legacy, Registration(update, 2)));
    }

    private static bool IsMfaTable(string table) => table is "spo_login_state" or "spo_recovery_code";

    private static bool IsMfaColumn(string table, string column) => table switch
    {
        "spo_security_settings" => column is "MfaRequirement" or "ExternalLoginSatisfiesMfa",
        "spo_security_challenge" => column is "SecondFactorSatisfied" or "VerifiedExternal",
        _ => false,
    };

    [ConformanceFact]
    public void TheMfaUpdateScaffoldsAndReplaysTheNewTablesAndNullableColumns()
    {
        static SpoModelBuilder Builder() => new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, _ => { });
        var create = Scaffold(Builder(), null, 1);
        var previous = JsonNode.Parse(create.Snapshot)!.AsObject();
        var entities = previous["entities"]!.AsArray();
        for (var index = entities.Count - 1; index >= 0; index--)
        {
            var entity = entities[index]!;
            var table = entity["table"]!.GetValue<string>();
            if (IsMfaTable(table))
            {
                entities.RemoveAt(index);
                continue;
            }

            var fields = entity["fields"]!.AsArray();
            for (var field = fields.Count - 1; field >= 0; field--)
                if (IsMfaColumn(table, fields[field]!["column"]!.GetValue<string>()))
                    fields.RemoveAt(field);
        }

        var update = Scaffold(Builder(), previous.ToJsonString(), 2);
        Assert.Equal(2, update.Operations.Count(operation => operation.Kind == SpoMigrationOperationKind.CreateTable));
        var columns = update.Operations.Where(operation => operation.Kind == SpoMigrationOperationKind.AddColumn).ToArray();
        Assert.Equal(4, columns.Length);
        Assert.All(columns, operation =>
        {
            Assert.True(IsMfaColumn(operation.Table, operation.Column!.Name));
            Assert.True(operation.Column.IsNullable);
        });
        Assert.False(update.LosesData);
        var legacy = new SpoMigrationRegistration("app", 1, "M1", new Replay(create.Operations, legacyWithoutMfa: true), null, false);
        ReplayMatchesModel(Migrating(Builder(), legacy, Registration(update, 2)));
    }

    private const string UpgradePassword = "sample-domain-password-42";
    private const string ReplacedPassword = "replacement password 32612";

    private static SpoModelBuilder Upgraded(SecurityCase shape)
    {
        var builder = new SpoModelBuilder().AddModule<SecPlainModule>();
        return shape == SecurityCase.External
            ? builder.UseSecurity(o => o.ExternalIdentity())
            : builder.UseSecurity(SpoPasswordPolicy.Default, o => o.Passkeys("example.com", "https://login.example.com").RequireMfa(SpoMfaRequirement.Optional));
    }

    // The columns 0.1.0-alpha.5 did not have are the ones the four legacy switches of Replay leave out; the tables are left out the same way.
    private static string Alpha5Snapshot(string snapshot)
    {
        var document = JsonNode.Parse(snapshot)!.AsObject();
        var entities = document["entities"]!.AsArray();
        for (var index = entities.Count - 1; index >= 0; index--)
        {
            var table = entities[index]!["table"]!.GetValue<string>();
            if (table == "spo_user_login" || IsSignInTable(table) || IsMfaTable(table))
            {
                entities.RemoveAt(index);
                continue;
            }
            var fields = entities[index]!["fields"]!.AsArray();
            for (var field = fields.Count - 1; field >= 0; field--)
            {
                var column = fields[field]!["column"]!.GetValue<string>();
                if (IsNewPasswordColumn(table, column) || IsMfaColumn(table, column) || (table == "spo_user" && column == "IsLocked"))
                    fields.RemoveAt(field);
            }
        }
        return document.ToJsonString();
    }

    // A database as 0.1.0-alpha.5 left it: the application's own table and the alpha.5 security tables, stamped at version 1 of its stream.
    private (SpoMigrationRegistration First, string Snapshot) CreateAlpha5Database(SecurityCase shape)
    {
        var current = Scaffold(Upgraded(shape), null, 1);
        var securityOnly = current.Operations.Where(o => o.Table != nameof(SecPlainNote)).ToArray();
        var first = new SpoMigrationRegistration("app", 1, "M1",
            new Replay(securityOnly, legacyWithoutCredentials: true, legacyWithoutUserService: true, legacyWithoutSignIn: true, legacyWithoutMfa: true), null, false);
        // An application of its own first, so that the database is not empty and the migration runs as written.
        Db.ApplyMigrations(new SpoModelBuilder().AddModule<SecPlainModule>().UseSchemaMode(SpoSchemaMode.Migrate).Build(NewProvider()));
        Db.ApplyMigrations(Migrating(new SpoModelBuilder().AddModule<SecPlainModule>(), first));
        return (first, Alpha5Snapshot(current.Snapshot));
    }

    private (Guid User, Guid Role) InsertAlpha5Rows()
    {
        var user = Guid.CreateVersion7();
        var role = Guid.CreateVersion7();
        const string at = "'2026-12-12 10:00:00'";
        Db.Execute("INSERT INTO \"spo_user\" (\"Id\", \"CreatedAt\", \"ModifiedAt\", \"Version\", \"UserName\", \"NormalizedUserName\", \"IsActive\", \"SecurityStamp\") "
            + $"VALUES ({Db.GuidLiteral(user)}, {at}, {at}, 1, 'member', 'MEMBER', TRUE, {Db.GuidLiteral(Guid.CreateVersion7())})");
        Db.Execute("INSERT INTO \"spo_role\" (\"Id\", \"CreatedAt\", \"ModifiedAt\", \"Version\", \"Name\", \"IsAdministrative\", \"IsCodeDefined\") "
            + $"VALUES ({Db.GuidLiteral(role)}, {at}, {at}, 1, 'Clerk', FALSE, FALSE)");
        Db.Execute("INSERT INTO \"spo_user_role\" (\"Id\", \"CreatedAt\", \"ModifiedAt\", \"Version\", \"User\", \"Role\", \"Company\") "
            + $"VALUES ({Db.GuidLiteral(Guid.CreateVersion7())}, {at}, {at}, 1, {Db.GuidLiteral(user)}, {Db.GuidLiteral(role)}, {Db.GuidLiteral(Guid.Empty)})");
        return (user, role);
    }

    private sealed class UpgradeKeys : ISpoTenantKeyProvider
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);

        public byte[]? GetRootKey(Guid tenantId) => key;

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(key);
    }

    private ISpoObjectSpaceFactory Layer(SpoModelDefinition definition, ISpoTenantKeyProvider? keys)
    {
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                if (keys is not null)
                    options.UseTenantKeys(keys, TimeSpan.FromSeconds(1), TimeSpan.Zero);
            }));
        factories.Add(factory);
        return factory;
    }

    // Each way of checking a schema accepts the upgraded database: opening the first ObjectSpace runs the check.
    private void SchemaChecksPass(SecurityCase shape, ISpoTenantKeyProvider? keys, SpoBaselineRegistration? baseline, params SpoMigrationRegistration[] migrations)
    {
        foreach (var mode in new[] { SpoSchemaMode.CheckOnly, SpoSchemaMode.RequireCurrent, SpoSchemaMode.CreateOrCheck })
        {
            var builder = Upgraded(shape).UseSchemaMode(mode).UseMigrations(migrations);
            if (baseline is not null)
                builder.UseBaseline(baseline);
            using var space = Layer(builder.Define(), keys).CreateSystemObjectSpace("check the upgraded schema");
            Assert.Empty(space.Query<SpoRole>().Where(role => role.Name == "absent").ToList());
        }
    }

    [ConformanceTheory]
    [InlineData("app", false)]
    [InlineData("spo.security", false)]
    [InlineData("app", true)]
    public async Task AnAlpha5DatabaseWithBuiltInUsersUpgradesByOneMigration(string stream, bool withoutHistory)
    {
        var (first, snapshot) = CreateAlpha5Database(SecurityCase.BuiltIn);
        var (userId, roleId) = InsertAlpha5Rows();
        // A database that CreateOrCheck made has the tables and no history: the old snapshot is its baseline.
        SpoBaselineRegistration? baseline = null;
        if (withoutHistory)
        {
            Db.Execute("DROP TABLE \"spo_migrations\"");
            baseline = new("app", 1, "Alpha5", snapshot);
        }

        var update = SpoMigrationScaffolder.Scaffold(Upgraded(SecurityCase.BuiltIn).Define(), NewProvider(), snapshot,
            new SpoMigrationScaffoldOptions { Stream = stream, Version = stream == "app" ? 2 : 1, Name = "SecurityUpgrade" });
        Assert.Empty(update.Refused);
        Assert.False(update.LosesData);
        var upgrade = new SpoMigrationRegistration(stream, stream == "app" ? 2 : 1, "SecurityUpgrade", new Replay(update.Operations), null, false);
        SpoMigrationRegistration[] migrations = withoutHistory ? [upgrade] : [first, upgrade];
        var builder = Upgraded(SecurityCase.BuiltIn).UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations);
        if (baseline is not null)
            builder.UseBaseline(baseline);
        // A model with multi-factor sign-in needs its key provider also to migrate, so the step runs on the application's data layer.
        var keys = new UpgradeKeys();
        var definition = builder.Define();
        var factory = Layer(definition, keys);
        Assert.Equal(withoutHistory ? SpoMigrationState.NotUnderMigrations : SpoMigrationState.Pending, (await factory.GetMigrationStatusAsync()).State);
        await factory.MigrateAsync();
        var status = await factory.GetMigrationStatusAsync();
        Assert.Equal(SpoMigrationState.Current, status.State);
        Assert.Equal(stream == "app" ? 2 : 1, status.Streams.Single(item => item.Stream == stream).CurrentVersion);

        SchemaChecksPass(SecurityCase.BuiltIn, keys, baseline, migrations);
        var security = SpoSecurity.Create(definition, factory);
        var users = SpoSecurity.CreateUserService(definition);

        // The old rows are there; the old user has no credential until an administrator sets one.
        await using (var space = factory.CreateSystemObjectSpace("set the first password after the upgrade"))
        {
            var user = (await space.GetObjectByKeyAsync<SpoUser>(userId))!;
            Assert.Equal("Clerk", (await space.GetObjectByKeyAsync<SpoRole>(roleId))!.Name);
            Assert.Equal(roleId, space.Query<SpoUserRole>().Single().RoleId);
            Assert.Null(user.PasswordHash);
            await users.SetPasswordAsync(space, user, UpgradePassword, mustChangePassword: true);
            await space.CommitChangesAsync();
        }

        // spo_security_challenge, then spo_user_state.
        var pending = await security.SignInWithPasswordAsync(null, "member", UpgradePassword);
        Assert.Equal(SpoSignInStatus.PasswordChangeRequired, pending.Status);
        var signedIn = await security.CompletePasswordChangeAsync(null, pending.Pending!, ReplacedPassword);
        Assert.Equal(SpoSignInStatus.Succeeded, signedIn.Status);

        // spo_login_state and spo_recovery_code.
        var enrollment = await security.BeginTotpEnrollmentAsync(signedIn.Context!);
        var confirmed = await security.ConfirmTotpEnrollmentAsync(null, enrollment.Pending, TotpCode(enrollment));
        Assert.Equal(SpoSignInStatus.Succeeded, confirmed.Status);
        var codes = await security.RegenerateRecoveryCodesAsync(confirmed.Context!);

        // spo_passkey.
        using var authenticator = new SoftwareAuthenticator();
        var request = await security.BeginPasskeyRegistrationAsync(codes.Context!);
        var registered = await security.CompletePasskeyRegistrationAsync(null, request.Pending,
            authenticator.Register(request, "https://login.example.com", 0));
        Assert.True(registered.Registered);

        // spo_user_login and the new settings and lock columns.
        await using (var space = factory.CreateSystemObjectSpace("link a login, lock and set the policy"))
        {
            var user = (await space.GetObjectByKeyAsync<SpoUser>(userId))!;
            await users.AddExternalLoginAsync(space, user, "example", "subject-1");
            var settings = space.CreateObject<SpoSecuritySettings>();
            settings.PasswordMinimumLength = 21;
            settings.MfaRequirement = SpoMfaRequirement.Optional;
            await space.CommitChangesAsync();
            await users.LockAsync(space, user);
            await space.CommitChangesAsync();
        }

        await using var check = factory.CreateSystemObjectSpace("inspect the upgraded rows");
        Assert.Single(check.Query<SpoUserState>().ToList());
        Assert.NotEmpty(check.Query<SpoSecurityChallenge>().ToList());
        Assert.Single(check.Query<SpoLoginState>().ToList());
        Assert.NotEmpty(check.Query<SpoRecoveryCode>().ToList());
        Assert.Single(check.Query<SpoPasskey>().ToList());
        Assert.Single(check.Query<SpoUserLogin>().ToList());
        Assert.Equal(21, check.Query<SpoSecuritySettings>().Single().PasswordMinimumLength);
        Assert.True((await check.GetObjectByKeyAsync<SpoUser>(userId))!.IsLocked);
    }

    [ConformanceFact]
    public async Task AnAlpha5DatabaseWithExternalIdentityUpgradesByOneMigration()
    {
        var (first, snapshot) = CreateAlpha5Database(SecurityCase.External);
        var update = Scaffold(Upgraded(SecurityCase.External), snapshot, 2);
        Assert.All(update.Operations, operation => Assert.Equal("spo_security_settings", operation.Table));
        var upgrade = Registration(update, 2);
        var model = Migrating(Upgraded(SecurityCase.External), first, upgrade);
        Db.ApplyMigrations(model);

        SchemaChecksPass(SecurityCase.External, null, null, first, upgrade);
        using var space = OpenSystem(model);
        var settings = space.CreateObject<SpoSecuritySettings>();
        await space.CommitChangesAsync();
        Assert.Equal(settings.Id, space.Query<SpoSecuritySettings>().Single().Id);
    }

    private static string TotpCode(SpoAuthenticatorEnrollment enrollment)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var secret = new byte[Totp.SecretLength];
        var buffer = 0;
        var bits = 0;
        var offset = 0;
        foreach (var character in enrollment.Secret)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(character, StringComparison.Ordinal);
            bits += 5;
            if (bits < 8)
                continue;
            bits -= 8;
            secret[offset++] = (byte)(buffer >> bits);
        }
        return Totp.CodeAt(secret, Totp.StepAt(DateTimeOffset.UtcNow)).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    [ConformanceFact]
    public async Task AStrongerTenantPasswordPolicyPersistsAndAWeakerPolicyIsRefused()
    {
        var policy = new SpoPasswordPolicy(minimumLength: 18, requireDigit: true);
        var model = new SpoModelBuilder().UseSecurity(policy, _ => { }).Build(NewProvider());
        using var space = OpenSystem(model);
        var settings = space.CreateObject<SpoSecuritySettings>();
        settings.Tenant = Guid.Empty;
        settings.PasswordMinimumLength = 21;
        settings.PasswordRequireSymbol = true;
        await space.CommitChangesAsync();
        Assert.True(space.Query<SpoSecurityVersion>().Single().Counter >= 1);
        var id = settings.Id;

        settings.PasswordRequireDigit = false;
#pragma warning disable SPO0090 // Exercise two successive settings changes through the same ObjectSpace.
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
#pragma warning restore SPO0090
        Assert.Contains(error.Rejections, item => item.Code == SpoSecurityException.PasswordPolicyBelowFloor);
        space.Rollback();
        using var check = OpenSystem(model);
        var stored = await check.GetObjectByKeyAsync<SpoSecuritySettings>(id);
        Assert.NotNull(stored);
        Assert.Equal(21, stored.PasswordMinimumLength);
        Assert.True(stored.PasswordRequireSymbol);
        Assert.Null(stored.PasswordRequireDigit);
    }

    [ConformanceFact]
    public async Task CredentialSubjectExportOmitsTheStoredCredential()
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, o => o.UserType<CredentialSubjectUser>())
            .AddModule<CredentialSubjectUserModule>().Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<CredentialSubjectUser>();
        user.UserName = "credential-export-test";
        user.PasswordHash = PhcString.Write(65536, 3, new byte[16], new byte[32]);
        await space.CommitChangesAsync();

        var export = await space.PersonalData.ExportSubjectAsync<CredentialSubjectUser>(new SpoKeyValue(user.Id));
        using var output = new MemoryStream();
        await export.WriteJsonAsync(output);
        var json = System.Text.Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("credential-export-test", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PasswordHash", json, StringComparison.Ordinal);
        Assert.DoesNotContain("$argon2id$", json, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task CredentialChangedDuringSavingRotatesTheAccessStamp()
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, o => o.UserType<CredentialInvariantUser>())
            .AddModule<CredentialInvariantUserModule>().Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<CredentialInvariantUser>();
        user.UserName = "credential-rotation-test";
        user.PasswordHash = PhcString.Write(65536, 3, new byte[16], new byte[32]);
        await space.CommitChangesAsync();
        var previous = user.SecurityStamp;
        var replacementSalt = new byte[16];
        replacementSalt[0] = 1;
        user.CredentialForSaving = PhcString.Write(65536, 3, replacementSalt, new byte[32]);
        user.DisplayName = "Updated";
        await space.CommitChangesAsync();
        Assert.NotEqual(previous, user.SecurityStamp);
    }

    [ConformanceFact]
    public async Task TheFinalCredentialInvariantAlsoAppliesToSystemCommits()
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, o => o.UserType<CredentialInvariantUser>())
            .AddModule<CredentialInvariantUserModule>().Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<CredentialInvariantUser>();
        user.UserName = "credential-validation-test";
        user.PasswordHash = PhcString.Write(65536, 3, new byte[16], new byte[32]);
        user.InvalidServerCredential = true;
        var error = await Record.ExceptionAsync(() => space.CommitChangesAsync());
        if (error is SpoCommitRejectedException rejection)
            Assert.Contains(rejection.Rejections, item => item.Code == SpoSecurityException.PasswordHashInvalid);
        else
            Assert.Equal(SpoSecurityException.PasswordHashInvalid, Assert.IsType<SpoAccessDeniedException>(error).ReasonCode);
        using var check = OpenSystem(model);
        Assert.Empty(check.Query<CredentialInvariantUser>().ToList());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FlagOnlyChangeAcceptsAnExistingVerifiableCredential(bool async)
    {
        var previousModel = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default,
            options => options.PasswordHashing()).Build(NewProvider());
        var encoded = PhcString.Write(65536, 3, new byte[16], new byte[32]);
        Guid initialStamp;
        using (var setup = OpenSystem(previousModel))
        {
            var user = setup.CreateObject<SpoUser>();
            user.UserName = "flag-policy-test";
            user.PasswordHash = encoded;
            await setup.CommitChangesAsync();
            initialStamp = user.SecurityStamp;
        }

        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options.PasswordHashing(memoryKiB: 98304, passes: 4)).Build(NewProvider());
        using var space = OpenSystem(model);
        var existing = space.Query<SpoUser>().Single();
        existing.MustChangePassword = true;
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        using var check = OpenSystem(model);
        var persisted = check.Query<SpoUser>().Single();
        Assert.Equal(encoded, persisted.PasswordHash);
        Assert.True(persisted.MustChangePassword);
        Assert.NotEqual(initialStamp, persisted.SecurityStamp);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CredentialChangedDuringServerSavingRotatesTheAccessStamp(bool async)
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, o => o.UserType<CredentialInvariantUser>())
            .AddModule<CredentialInvariantUserModule>().UseAudit(SpoAuditLevel.Security, audit => audit.NoSeals()).Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<CredentialInvariantUser>();
        user.UserName = "late-credential-test";
        user.PasswordHash = PhcString.Write(65536, 3, new byte[16], Enumerable.Repeat((byte)1, 32).ToArray());
        await space.CommitChangesAsync();
        var previous = user.SecurityStamp;
        var encoded = PhcString.Write(65536, 3, new byte[16], new byte[32]);
        user.CredentialForServerSaving = encoded;
        user.DisplayName = "Updated";
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        using var check = OpenSystem(model);
        var persisted = check.Query<CredentialInvariantUser>().Single();
        Assert.Equal(encoded, persisted.PasswordHash);
        Assert.NotEqual(previous, persisted.SecurityStamp);
        Assert.Single(await check.Audit.Query().ToListAsync(), entry => entry.Kind == SpoAuditKind.PasswordChanged);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AServerCredentialChangeChecksExternalLoginsInTheCommitMode(bool async)
    {
        var definition = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, options => options
            .UserType<CredentialInvariantUser>().PasswordLogin(SpoPasswordLogin.DisabledWhenExternalLinked))
            .AddModule<CredentialInvariantUserModule>().Define();
        var checks = new List<bool>();
        var provider = CommitFaultProvider.Wrap(NewProvider());
        provider.OnQueryMode = (query, asynchronous) =>
        {
            if (query.Table.Name == "spo_user_login")
                checks.Add(asynchronous);
        };
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        await using var space = factory.CreateSystemObjectSpace("test credential validation");
        var user = space.CreateObject<CredentialInvariantUser>();
        user.UserName = "late-credential-check";
        user.PasswordHash = PhcString.Write(65536, 3, new byte[16], Enumerable.Repeat((byte)1, 32).ToArray());
        await space.CommitChangesAsync();
        checks.Clear();

        user.CredentialForServerSaving = PhcString.Write(65536, 3, new byte[16], new byte[32]);
        user.DisplayName = "Updated";
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        Assert.NotEmpty(checks);
        Assert.All(checks, mode => Assert.Equal(async, mode));
    }

    [ConformanceTheory]
    [InlineData(nameof(SpoUser.PasswordHash))]
    [InlineData(nameof(SpoUser.MustChangePassword))]
    [InlineData(nameof(SpoUser.SecurityStamp))]
    [InlineData(nameof(SpoUser.IsLocked))]
    public void CredentialFieldsCannotBeChangedBySystemBulkUpdate(string field)
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, _ => { }).Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<SpoUser>();
        user.UserName = "bulk-credential-test";
        user.PasswordHash = PhcString.Write(65536, 3, new byte[16], Enumerable.Repeat((byte)1, 32).ToArray());
        space.CommitChanges();
        var query = space.Query<SpoUser>().WithoutHooks();
        var error = Assert.Throws<SpoAccessDeniedException>(() => _ = field switch
        {
            nameof(SpoUser.PasswordHash) => query.ExecuteUpdate(s => s.Set(u => u.PasswordHash, PhcString.Write(65536, 3, new byte[16], new byte[32]))),
            nameof(SpoUser.MustChangePassword) => query.ExecuteUpdate(s => s.Set(u => u.MustChangePassword, (bool?)true)),
            nameof(SpoUser.IsLocked) => query.ExecuteUpdate(s => s.Set(u => u.IsLocked, (bool?)true)),
            _ => query.ExecuteUpdate(s => s.Set(u => u.SecurityStamp, Guid.NewGuid())),
        });
        Assert.Equal(DenialExplanation.HookBypassed, error.ReasonCode);
    }

    [ConformanceFact]
    public async Task StoredCredentialMustMeetTheModelHashingCosts()
    {
        var model = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, _ => { }).Build(NewProvider());
        using var space = OpenSystem(model);
        var user = space.CreateObject<SpoUser>();
        user.UserName = "credential-cost-test";
        user.PasswordHash = PhcString.Write(19456, 2, new byte[16], new byte[32]);
        var error = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
        Assert.Contains(error.Rejections, rejection => rejection.Code == SpoSecurityException.PasswordHashInvalid);
    }

    [ConformanceFact]
    public async Task CredentialContentsStayOutOfAuditTraceValuesAndRejectionMessages()
    {
        const string marker = "password-marker-9U5Q";
        var trace = new RecordingTrace();
        var definition = new SpoModelBuilder().UseSecurity(SpoPasswordPolicy.Default, _ => { }).UseTrace(trace)
            .UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                options.LogParameterValues();
            }));
        var realm = Assert.IsType<SecurityRealm>(definition.Options.ContextAdmission);
        var encoded = await realm.Passwords!.HashAsync(marker);
        var hash = Assert.IsType<string>(encoded.Phc);
        using var space = factory.CreateSystemObjectSpace("test credential protection");
        var user = space.CreateObject<SpoUser>();
        user.UserName = "audit-user";
        user.PasswordHash = hash;
        user.MustChangePassword = true;
        await space.CommitChangesAsync();
        Assert.Equal(hash, space.Query<SpoUser>().Single().PasswordHash);

        var statements = trace.Entries.Where(entry => entry.Command?.Sql.Contains("PasswordHash", StringComparison.Ordinal) == true).ToArray();
        Assert.NotEmpty(statements);
        Assert.Contains(statements.SelectMany(entry => entry.Command!.Parameters), parameter => parameter.Value == "<redacted>");
        Assert.All(trace.Entries, entry =>
        {
            Assert.DoesNotContain(marker, entry.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain(hash, entry.AllText, StringComparison.Ordinal);
            foreach (var parameter in entry.Command?.Parameters ?? [])
            {
                Assert.DoesNotContain(marker, parameter.Value ?? "", StringComparison.Ordinal);
                Assert.DoesNotContain(hash, parameter.Value ?? "", StringComparison.Ordinal);
            }
        });

        var entries = await space.Audit.Query().ByEntity<SpoUser>().IncludeValues().ToListAsync();
        Assert.NotEmpty(entries);
        var passwordValue = Assert.Single(entries.SelectMany(entry => entry.Values), value => value.FieldNumber == 6);
        Assert.Equal(SpoAuditTreatment.Exclude, passwordValue.Treatment);
        Assert.Equal("[excluded]", passwordValue.NewValue);
        var excludedRows = Db.Scalar("""
            SELECT COUNT(*) FROM "spo_audit_value"
            WHERE "field_name" = 'PasswordHash' AND "old_value" IS NULL AND "new_value" IS NULL
              AND "old_hint" IS NULL AND "new_hint" IS NULL
            """);
        Assert.Equal(1L, Convert.ToInt64(excludedRows, System.Globalization.CultureInfo.InvariantCulture));
        user.PasswordHash = marker;
#pragma warning disable SPO0090 // Exercise an invalid credential update after the successful insert.
        var rejected = await Assert.ThrowsAsync<SpoCommitRejectedException>(() => space.CommitChangesAsync());
#pragma warning restore SPO0090
        Assert.Contains(rejected.Rejections, item => item.Code == SpoSecurityException.PasswordHashInvalid);
        Assert.DoesNotContain(marker, rejected.ToString(), StringComparison.Ordinal);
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
