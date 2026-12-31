using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Security;

[SpoEntity("2e356e46-751b-4b79-a463-c85474fbc67c"), SpoSoftDelete(false)]
public sealed partial class WgHardDelete : SPOBaseObject
{
    [SpoField(1)] public bool InternalHold { get => field; set => SetPropertyValue(nameof(InternalHold), ref field, value); }
}

public sealed class WgHardDeleteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WgHardDelete.SpoMetadata];
}

/// <summary>
/// The security write gate per row company, structured denial explanations (no values), <see cref="ISpoSecurity.CanAsync"/>
/// checks in type and object forms, and fail-closed enforcement when a derived <see cref="SpoUser"/> bypasses its hooks
/// (card P1.F14.7, D-88, D-89, D-105 (9), D-149).
/// </summary>
public abstract class SecurityWriteGateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-00000000147a");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-00000000147b");
    // The diagnostic may show this key even though it contains the two private numeric sentinels.
    private static readonly Guid SmallDocumentInCompanyA = new("0195f3a0-0000-7000-8000-777774242420");
    private const string SentinelTitle = "SENTINEL-TITLE-TOPSECRET-991";
    private const int SentinelAmount = 77777;
    private const int SentinelSecret = 424242;

    private readonly RecordingTrace trace = new();

    private sealed class CacheClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private sealed class Env(SpoModelDefinition definition, ISpoObjectSpaceFactory factory, ISpoSecurity security, bool external) : IDisposable
    {
        internal SpoModelDefinition Definition { get; } = definition;

        internal ISpoObjectSpaceFactory Factory { get; } = factory;

        internal ISpoSecurity Security { get; } = security;

        internal bool External { get; } = external;

        public void Dispose() => ((IDisposable)Factory).Dispose();
    }

    // Manager: All on QfDoc (including Secret read/write), Read on QfShared.
    // Clerk: Read | Write on QfDoc where Amount < 100 (no Create, no Delete, no Restore, no Secret write); Read on QfShared where Level < 5.
    // Creator: Read | Create on QfDoc where Amount < 100 (no Write, no Delete).
    // Reader: Read on QfShared only.
    private async Task<Env> MakeAsync(SecurityCase shape, TimeProvider? clock = null, Guid? smallDocumentInCompanyA = null)
    {
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            if (shape == SecurityCase.External)
                o.ExternalIdentity();
            o.ProtectField<QfDoc>(d => d.Secret);
            o.ProtectField<WgHardDelete>(d => d.InternalHold);
            o.Roles(r =>
            {
                r.Add("Wg.Manager").Allow<QfDoc>(SpoOperations.All).AllowField<QfDoc>(d => d.Secret, SpoOperations.Read | SpoOperations.Write)
                    .Allow<QfShared>(SpoOperations.Read);
                r.Add("Wg.Clerk").Allow<QfDoc>(SpoOperations.Read | SpoOperations.Write, d => d.Amount < 100)
                    .Allow<QfShared>(SpoOperations.Read, s => s.Level < 5);
                r.Add("Wg.Creator").Allow<QfDoc>(SpoOperations.Read | SpoOperations.Create, d => d.Amount < 100);
                r.Add("Wg.Reader").Allow<QfShared>(SpoOperations.Read);
                r.Add("Wg.HardDeleteReader").Allow<WgHardDelete>(SpoOperations.Read)
                    .AllowField<WgHardDelete>(d => d.InternalHold, SpoOperations.Read);
                r.Add("Wg.Navigator").Allow<QfShared>(SpoOperations.Navigate);
                r.Add("Wg.Remover").Allow<QfDoc>(SpoOperations.Read | SpoOperations.Delete)
                    .Allow<WgHardDelete>(SpoOperations.Read | SpoOperations.Delete).AllowField<WgHardDelete>(d => d.InternalHold, SpoOperations.Read);
            });
        }).AddModule<QueryFilterModelModule>().AddModule<WgHardDeleteModule>().UseCompanyMode().UseTrace(trace).UseTimeProvider(clock ?? TimeProvider.System).Define();
        var provider = NewProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);
        await SeedAsync(factory, smallDocumentInCompanyA);
        return new Env(definition, factory, security, shape == SecurityCase.External);
    }

    private static async Task SeedAsync(ISpoObjectSpaceFactory factory, Guid? smallDocumentInCompanyA)
    {
        foreach (var (company, prefix) in new[] { (CompanyA, "a"), (CompanyB, "b") })
        {
            using var space = factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([company]));
            foreach (var (size, amount) in new[] { ("small", 10), ("big", 500) })
            {
                var doc = company == CompanyA && size == "small" && smallDocumentInCompanyA is { } key
                    ? space.CreateObject<QfDoc>(key)
                    : space.CreateObject<QfDoc>();
                doc.Title = prefix + "-" + size;
                doc.Amount = amount;
                doc.Secret = 1;
                space.SetCompanyOf(doc, company);
            }
            var deleted = space.CreateObject<QfDoc>();
            deleted.Title = prefix + "-deleted";
            deleted.Amount = 20;
            deleted.Secret = 1;
            space.SetCompanyOf(deleted, company);
            await space.CommitChangesAsync();

            space.Delete(deleted);
            await space.CommitChangesAsync();
        }
        using (var space = factory.CreateSystemObjectSpace("test"))
        {
            var shared = space.CreateObject<QfShared>();
            shared.Name = "shared-low";
            shared.Level = 1;
            await space.CommitChangesAsync();
        }
    }

    private static async Task<SpoSecurityContext> ActorAsync(Env env, string[] rolesInA, string[] rolesInB, Guid? currentCompany = null, bool bothActive = true)
    {
        var current = currentCompany ?? CompanyA;
        SpoSecurityContext context;
        if (env.External)
        {
            context = env.Security.CreateContext(new SpoExternalIdentity
            {
                UserId = "u-" + Guid.CreateVersion7().ToString("N"),
                Roles = [.. rolesInA.Union(rolesInB)],
                AllowedCompanyIds = [CompanyA, CompanyB],
            }).WithCompany(current);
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
                    var allow = space.CreateObject<SpoUserCompany>();
                    allow.User = user;
                    allow.Company = company;
                }
                foreach (var (company, roles) in new[] { (CompanyA, rolesInA), (CompanyB, rolesInB) })
                {
                    foreach (var name in roles)
                    {
                        var assignment = space.CreateObject<SpoUserRole>();
                        assignment.User = user;
                        assignment.Role = space.Query<SpoRole>().Single(r => r.Name == name);
                        assignment.Company = company;
                    }
                }
                await space.CommitChangesAsync();
                key = user.Id;
                stamp = user.SecurityStamp;
            }
            context = await env.Security.CreateContextAsync(null, key, stamp, current);
        }
        return bothActive ? context.WithActiveCompanies([CompanyA, CompanyB]) : context;
    }

    [ConformanceFact]
    public async Task AHardDeleteUsesNoWriteGrantForChangedFields()
    {
        using var env = await MakeAsync(SecurityCase.External);
        Guid key;
        await using (var seed = env.Factory.CreateSystemObjectSpace("seed hard-delete row"))
        {
            var row = seed.CreateObject<WgHardDelete>();
            await seed.CommitChangesAsync();
            key = row.Id;
        }

        var readOnly = await ActorAsync(env, ["Wg.HardDeleteReader"], ["Wg.HardDeleteReader"]);
        await using (var deniedSpace = Open(env, readOnly))
        {
            var row = Assert.IsType<WgHardDelete>(await deniedSpace.GetObjectByKeyAsync<WgHardDelete>(key));
            deniedSpace.Delete(row);
            var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => deniedSpace.CommitChangesAsync());
            Assert.Equal((SpoWriteOperation.Delete, DenialExplanation.TypeNotGranted), (denied.Operation, denied.ReasonCode));
        }
        await using (var reader = Open(env, readOnly))
            Assert.NotNull(await reader.GetObjectByKeyAsync<WgHardDelete>(key));

        await using (var remove = Open(env, await ActorAsync(env, ["Wg.Remover"], ["Wg.Remover"])))
        {
            var row = Assert.IsType<WgHardDelete>(await remove.GetObjectByKeyAsync<WgHardDelete>(key));
            row.InternalHold = true;
            remove.Delete(row);
            await remove.CommitChangesAsync();
        }

        await using var verify = env.Factory.CreateSystemObjectSpace("verify hard delete");
        Assert.Null(await verify.GetObjectByKeyAsync<WgHardDelete>(key));
    }

    [ConformanceFact]
    public async Task CanAsyncDistinguishesReadAndNavigateGrants()
    {
        using var env = await MakeAsync(SecurityCase.External);
        var navigator = await ActorAsync(env, ["Wg.Navigator"], ["Wg.Navigator"]);
        var reader = await ActorAsync(env, ["Wg.Reader"], ["Wg.Reader"]);

        Assert.True(await env.Security.CanAsync(navigator, SpoOperations.Navigate, typeof(QfShared)));
        Assert.False(await env.Security.CanAsync(navigator, SpoOperations.Read, typeof(QfShared)));
        Assert.True(await env.Security.CanAsync(reader, SpoOperations.Read, typeof(QfShared)));
        Assert.False(await env.Security.CanAsync(reader, SpoOperations.Navigate, typeof(QfShared)));
    }

    private static ISpoObjectSpace Open(Env env, SpoSecurityContext context) =>
        env.Factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });

    private static void AssertNoValuesLeaked(SpoAccessDeniedException ex, Guid expectedKey)
    {
        Assert.NotNull(ex.Explanation);
        var exp = ex.Explanation!;
        // Only the explanation may show the expected row key. Keep checking the whole exception message.
        var keyLabel = $" [{expectedKey:D}]";
        var combined = string.Join("\n", ex.Message,
            exp.Summary.Replace(keyLabel, "", StringComparison.Ordinal),
            exp.ToString().Replace(keyLabel, "", StringComparison.Ordinal),
            exp.Entity, exp.Field ?? "", exp.ReasonCode, string.Join(",", exp.ConsideredRoles), string.Join(",", exp.UnknownRoles));
        Assert.DoesNotContain(SentinelTitle, combined, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelAmount.ToString(CultureInfo.InvariantCulture), combined, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelSecret.ToString(CultureInfo.InvariantCulture), combined, StringComparison.Ordinal);
    }

    // ---- a soft delete that changes fields, and a change set applied on the server ----

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASoftDeleteThatChangesAFieldIsAskedAsAnUpdateTooAndExplained(bool async)
    {
        using var env = await MakeAsync(SecurityCase.External);
        using var space = Open(env, await ActorAsync(env, ["Wg.Remover"], ["Wg.Remover"]));
        var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small");
        doc.Title = "changed";
        space.Delete(doc);

        var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(async () =>
        {
            if (async)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
        });

        Assert.Equal((SpoWriteOperation.Update, DenialExplanation.TypeNotGranted), (denied.Operation, denied.ReasonCode));
        Assert.NotNull(denied.Explanation);
        Assert.Equal(doc.Id.ToString("D"), denied.Explanation!.Key);
    }

    private static int DocField(string name) => QfDoc.SpoMetadata.Properties.Single(p => p.ClrName == name).Number;

    private static SpoWireField Wire(string name, object value) => new(DocField(name), SpoWireValue.From(value));

    private static async Task<SpoRemoteCommitAnswer> ApplyAsync(Env env, SpoSecurityContext context, bool async, SpoRemoteChange entry)
    {
        using var server = (SpoObjectSpace)Open(env, context);
        server.RunningSide = SpoHookSide.Server;
        var set = new SpoChangeSet { RequestId = Guid.CreateVersion7(), Entries = [entry] };
        return async ? await server.ApplyChangeSetAsync(true, set, null, default) : server.ApplyChangeSetAsync(false, set, null, default).GetAwaiter().GetResult();
    }

    private static SpoChangeInsert InsertDoc(params SpoWireField[] fields) =>
        new() { Entity = QfDoc.SpoMetadata.Id.Value, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = fields };

    private static SpoChangeUpdate UpdateDoc(Guid key, long version, params SpoWireField[] fields) =>
        new() { Entity = QfDoc.SpoMetadata.Id.Value, Key = SpoWireValue.From(key), Version = version, Fields = fields };

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangeSetWithoutRightsIsAnsweredTheSameForAProtectedAndAnUnprotectedField(bool async)
    {
        using var env = await MakeAsync(SecurityCase.External);
        var context = await ActorAsync(env, ["Wg.Reader"], ["Wg.Reader"]);

        foreach (var field in new[] { Wire(nameof(QfDoc.Title), "x"), Wire(nameof(QfDoc.Secret), 1) })
        {
            await Assert.ThrowsAsync<SpoConcurrencyException>(() => ApplyAsync(env, context, async, UpdateDoc(Guid.CreateVersion7(), 1, field)));
            var insert = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => ApplyAsync(env, context, async, InsertDoc(field)));
            Assert.Equal((SpoWriteOperation.Insert, DenialExplanation.TypeNotGranted), (insert.Operation, insert.ReasonCode));
        }
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangeSetIsRefusedForAProtectedFieldSentWithTheValueItHasAlready(bool async)
    {
        using var env = await MakeAsync(SecurityCase.External);
        var context = await ActorAsync(env, ["Wg.Clerk", "Wg.Creator"], ["Wg.Clerk", "Wg.Creator"]);
        QfDoc stored;
        using (var space = env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA])))
            stored = space.Query<QfDoc>().Single(d => d.Title == "a-small");

        // The stored value on an update, and the value of a new object on an insert.
        var update = await Assert.ThrowsAsync<SpoAccessDeniedException>(() =>
            ApplyAsync(env, context, async, UpdateDoc(stored.Id, stored.Version, Wire(nameof(QfDoc.Secret), 1))));
        var insert = await Assert.ThrowsAsync<SpoAccessDeniedException>(() =>
            ApplyAsync(env, context, async, InsertDoc(Wire(nameof(QfDoc.Title), "new"), Wire(nameof(QfDoc.Secret), 0))));

        Assert.Equal((SpoWriteOperation.Update, DenialExplanation.FieldNotGranted), (update.Operation, update.ReasonCode));
        Assert.Equal((SpoWriteOperation.Insert, DenialExplanation.FieldNotGranted), (insert.Operation, insert.ReasonCode));
        var saved = await ApplyAsync(env, context, async, InsertDoc(Wire(nameof(QfDoc.Title), "new")));
        Assert.Equal(SpoRemoteEntryStatus.Saved, saved.Entries[0].Status);
    }

    // ---- per-row company write gate & structured explanations ----

    [ConformanceTheory]
    [InlineData(SecurityCase.BuiltIn)]
    [InlineData(SecurityCase.External)]
    public async Task MovingARowOutOfWhatItsCompanysRoleAllowsIsDeniedWithExplanationAndNoValues(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, smallDocumentInCompanyA: SmallDocumentInCompanyA);
        var roles = shape == SecurityCase.External ? new[] { "Wg.Clerk", "Ghost.Role" } : new[] { "Wg.Clerk" };
        var ctx = await ActorAsync(env, roles, roles);
        using var space = Open(env, ctx);

        var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small");
        doc.Title = SentinelTitle;
        doc.Amount = SentinelAmount; // violates Amount < 100

        var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        Assert.Equal("SPO1168", ex.Code);
        Assert.Equal(SpoWriteOperation.Update, ex.Operation);
        Assert.Equal(DenialExplanation.CriteriaNotMatched, ex.ReasonCode);
        Assert.NotNull(ex.Explanation);
        Assert.Equal(SpoWriteOperation.Update, ex.Explanation!.Operation);
        Assert.Equal(typeof(QfDoc).FullName, ex.Explanation.Entity);
        Assert.Equal(doc.Id.ToString("D"), ex.Explanation.Key);
        Assert.Null(ex.Explanation.Field);
        Assert.Equal(CompanyA, ex.Explanation.CompanyId);
        Assert.Contains("Wg.Clerk", ex.Explanation.ConsideredRoles);
        if (shape == SecurityCase.External)
            Assert.Contains("Ghost.Role", ex.Explanation.UnknownRoles);
        else
            Assert.Empty(ex.Explanation.UnknownRoles);
        AssertNoValuesLeaked(ex, doc.Id);

        // Nothing was saved.
        using var verify = env.Factory.CreateSystemObjectSpace("test", SpoTenantScope.ForCompanies([CompanyA]));
        var stored = verify.GetObjectByKey<QfDoc>(doc.Id)!;
        Assert.Equal(10, stored.Amount);
        Assert.Equal("a-small", stored.Title);
    }

    [ConformanceFact]
    public async Task PerRowCompanyGrantsAreCheckedAgainstEachRowsCompany()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        // Manager in CompanyA (All), Clerk in CompanyB (Read | Write where Amount < 100, no Create, no Delete).
        var ctx = await ActorAsync(env, ["Wg.Manager"], ["Wg.Clerk"], currentCompany: CompanyB);
        using var space = Open(env, ctx);

        // Creating in CompanyB (current company = B, where actor is Clerk without Create): denied.
        var createdInB = space.CreateObject<QfDoc>();
        createdInB.Title = SentinelTitle;
        createdInB.Amount = 10;
        var createEx = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        Assert.Equal(DenialExplanation.TypeNotGranted, createEx.ReasonCode);
        Assert.Equal(CompanyB, createEx.Explanation!.CompanyId);
        Assert.Equal(["Wg.Clerk"], createEx.Explanation.ConsideredRoles);
        AssertNoValuesLeaked(createEx, createdInB.Id);

        // Discard and test updating a row from CompanyA (where actor is Manager) vs CompanyB (where actor is Clerk).
        space.Rollback();
        var docA = space.Query<QfDoc>().Single(d => d.Title == "a-big");
        docA.Amount = 999; // Manager in A may update any amount
        await space.CommitChangesAsync();

        var docB = space.Query<QfDoc>().Single(d => d.Title == "b-small");
        docB.Amount = SentinelAmount; // Clerk in B may not raise Amount above 100
        var updateEx = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        Assert.Equal(DenialExplanation.CriteriaNotMatched, updateEx.ReasonCode);
        Assert.Equal(CompanyB, updateEx.Explanation!.CompanyId);
        Assert.Equal(["Wg.Clerk"], updateEx.Explanation.ConsideredRoles);
        AssertNoValuesLeaked(updateEx, docB.Id);

        // Deleting a row in CompanyB fails (Clerk has no Delete), while deleting in CompanyA succeeds (Manager has All).
        space.Rollback();
        space.Delete(space.Query<QfDoc>().Single(d => d.Title == "b-small"));
        var deleteEx = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        Assert.Equal(DenialExplanation.TypeNotGranted, deleteEx.ReasonCode);
        Assert.Equal(SpoWriteOperation.Delete, deleteEx.Explanation!.Operation);
        Assert.Equal(CompanyB, deleteEx.Explanation.CompanyId);

        space.Rollback();
        space.Delete(space.Query<QfDoc>().Single(d => d.Title == "a-small"));
        await space.CommitChangesAsync();
    }

    [ConformanceFact]
    public async Task MovingARowBetweenCompaniesNeedsWriteInOldCompanyAndCreateInNewCompany()
    {
        using var env = await MakeAsync(SecurityCase.BuiltIn);
        var gate = env.Definition.Options.WriteGates.OfType<SecurityWriteGate>().Single();

        // Case 1: Write in CompanyA (Clerk), Create in CompanyB (Creator) -> moving A -> B is ALLOWED.
        var canMoveCtx = await ActorAsync(env, ["Wg.Clerk"], ["Wg.Creator"]);
        using (var space = Open(env, canMoveCtx))
        {
            var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small");
            doc.Title = "moved";
            var allowed = gate.CheckForCompanyMove(QfDoc.SpoMetadata, doc, canMoveCtx, space, originalCompanyId: CompanyA, targetCompanyId: CompanyB);
            Assert.True(allowed.IsAllowed);
        }

        // Case 2: Write in CompanyA (Clerk), only Clerk (no Create) in CompanyB -> moving A -> B is DENIED on CompanyB.
        var noCreateInBCtx = await ActorAsync(env, ["Wg.Clerk"], ["Wg.Clerk"]);
        using (var space = Open(env, noCreateInBCtx))
        {
            var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small");
            doc.Title = SentinelTitle;
            var denied = gate.CheckForCompanyMove(QfDoc.SpoMetadata, doc, noCreateInBCtx, space, originalCompanyId: CompanyA, targetCompanyId: CompanyB);
            Assert.False(denied.IsAllowed);
            Assert.Equal(DenialExplanation.TypeNotGranted, denied.ReasonCode);
            Assert.NotNull(denied.Explanation);
            Assert.Equal(CompanyB, denied.Explanation!.CompanyId);
            Assert.Equal(["Wg.Clerk"], denied.Explanation.ConsideredRoles);
            Assert.DoesNotContain(SentinelTitle, denied.Explanation.Summary, StringComparison.Ordinal);
        }

        // Case 3: Creator (no Write) in CompanyA, Manager (All) in CompanyB -> moving A -> B is DENIED on CompanyA.
        var noWriteInACtx = await ActorAsync(env, ["Wg.Creator"], ["Wg.Manager"]);
        using (var space = Open(env, noWriteInACtx))
        {
            var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small");
            doc.Title = SentinelTitle;
            var denied = gate.CheckForCompanyMove(QfDoc.SpoMetadata, doc, noWriteInACtx, space, originalCompanyId: CompanyA, targetCompanyId: CompanyB);
            Assert.False(denied.IsAllowed);
            Assert.Equal(DenialExplanation.TypeNotGranted, denied.ReasonCode);
            Assert.NotNull(denied.Explanation);
            Assert.Equal(CompanyA, denied.Explanation!.CompanyId);
            Assert.Equal(["Wg.Creator"], denied.Explanation.ConsideredRoles);
        }
    }

    [ConformanceTheory]
    [InlineData(SecurityCase.BuiltIn)]
    [InlineData(SecurityCase.External)]
    public async Task ProtectedFieldDenialExplainsTheFieldAndLeaksNoValue(SecurityCase shape)
    {
        using var env = await MakeAsync(shape, smallDocumentInCompanyA: SmallDocumentInCompanyA);
        var roles = shape == SecurityCase.External ? new[] { "Wg.Clerk", "Missing.ExternalRole" } : new[] { "Wg.Clerk" };
        var ctx = await ActorAsync(env, roles, roles);
        using var space = Open(env, ctx);

        var doc = space.Query<QfDoc>().Single(d => d.Title == "a-small");
        doc.Secret = SentinelSecret; // protected field, Clerk has no Write grant on Secret

        var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        Assert.Equal("SPO1168", ex.Code);
        Assert.Equal(DenialExplanation.FieldNotGranted, ex.ReasonCode);
        Assert.NotNull(ex.Explanation);
        Assert.Equal(nameof(QfDoc.Secret), ex.Explanation!.Field);
        Assert.Equal(typeof(QfDoc).FullName, ex.Explanation.Entity);
        Assert.Equal(CompanyA, ex.Explanation.CompanyId);
        Assert.Contains("Wg.Clerk", ex.Explanation.ConsideredRoles);
        if (shape == SecurityCase.External)
            Assert.Contains("Missing.ExternalRole", ex.Explanation.UnknownRoles);
        AssertNoValuesLeaked(ex, doc.Id);
    }

    [ConformanceFact]
    public async Task ExternalContextWithOnlyUnknownRolesListsThemInExplanationAndDeniesWrite()
    {
        using var env = await MakeAsync(SecurityCase.External);
        var ctx = await ActorAsync(env, ["Unknown.Alpha", "Unknown.Beta"], ["Unknown.Alpha", "Unknown.Beta"]);
        using var space = Open(env, ctx);

        var doc = space.CreateObject<QfDoc>();
        doc.Title = SentinelTitle;
        doc.Amount = 10;

        var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
        Assert.Equal("SPO1168", ex.Code);
        Assert.Equal(DenialExplanation.TypeNotGranted, ex.ReasonCode);
        Assert.NotNull(ex.Explanation);
        Assert.Empty(ex.Explanation!.ConsideredRoles);
        Assert.Equal(["Unknown.Alpha", "Unknown.Beta"], ex.Explanation.UnknownRoles);
        AssertNoValuesLeaked(ex, doc.Id);
    }

    // ---- CanAsync agrees with the gate on ten prepared cases (type + object forms, built-in & external) ----

    [ConformanceTheory]
    [InlineData(SecurityCase.BuiltIn)]
    [InlineData(SecurityCase.External)]
    public async Task CanAsyncAgreesWithWriteGateOnTenPreparedCases(SecurityCase shape)
    {
        // Cache freshness must stay constant between warming the cache and counting statements.
        using var env = await MakeAsync(shape, new CacheClock());
        var manager = await ActorAsync(env, ["Wg.Manager"], ["Wg.Manager"]);
        var clerk = await ActorAsync(env, ["Wg.Clerk"], ["Wg.Clerk"]);
        var creator = await ActorAsync(env, ["Wg.Creator"], ["Wg.Creator"]);
        var reader = await ActorAsync(env, ["Wg.Reader"], ["Wg.Reader"]);
        var nobody = shape == SecurityCase.External
            ? await ActorAsync(env, ["NoSuch.Role"], ["NoSuch.Role"])
            : await ActorAsync(env, [], []);

        // Type-level CanAsync checks warm the cache, then verify subsequent calls issue ZERO database commands.
        Assert.True(await env.Security.CanAsync(manager, SpoOperations.Create, typeof(QfDoc)));
        Assert.True(await env.Security.CanAsync(manager, SpoOperations.All, typeof(QfDoc)));
        Assert.False(await env.Security.CanAsync(clerk, SpoOperations.Create, typeof(QfDoc)));
        Assert.True(await env.Security.CanAsync(clerk, SpoOperations.Write, typeof(QfDoc)));
        Assert.False(await env.Security.CanAsync(clerk, SpoOperations.Delete, typeof(QfDoc)));
        Assert.True(await env.Security.CanAsync(creator, SpoOperations.Create, typeof(QfDoc)));
        Assert.False(await env.Security.CanAsync(creator, SpoOperations.Write, typeof(QfDoc)));
        Assert.False(await env.Security.CanAsync(reader, SpoOperations.Write, typeof(QfShared)));
        Assert.True(await env.Security.CanAsync(reader, SpoOperations.Read, typeof(QfShared)));
        Assert.False(await env.Security.CanAsync(nobody, SpoOperations.Create, typeof(QfDoc)));

        var countBefore = trace.Entries.Count;
        Assert.True(await env.Security.CanAsync(manager, SpoOperations.Create, typeof(QfDoc)));
        Assert.False(await env.Security.CanAsync(clerk, SpoOperations.Delete, typeof(QfDoc)));
        Assert.Equal(countBefore, trace.Entries.Count); // zero database calls once cached

        // Ten prepared object-level cases: CanAsync(ctx, op, obj) must agree with what CommitChangesAsync does.
        async Task CheckCaseAsync(string name, SpoSecurityContext ctx, SpoOperations op, Func<ISpoObjectSpace, SPOLiteObject> prepare, bool expectedAllowed)
        {
            using var space = Open(env, ctx);
            var obj = prepare(space);
            var can = await env.Security.CanAsync(ctx, op, obj);
            Assert.True(can == expectedAllowed, $"Case '{name}': CanAsync returned {can}, expected {expectedAllowed}");

            if (expectedAllowed)
            {
                await space.CommitChangesAsync();
            }
            else
            {
                var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
                Assert.NotNull(ex.Explanation);
            }
        }

        // Case 1: Manager creates small doc -> allowed
        await CheckCaseAsync("1-manager-create-small", manager, SpoOperations.Create, s =>
        {
            var d = s.CreateObject<QfDoc>();
            d.Title = "c1";
            d.Amount = 10;
            return d;
        }, expectedAllowed: true);

        // Case 2: Manager creates big doc -> allowed
        await CheckCaseAsync("2-manager-create-big", manager, SpoOperations.Create, s =>
        {
            var d = s.CreateObject<QfDoc>();
            d.Title = "c2";
            d.Amount = 500;
            return d;
        }, expectedAllowed: true);

        // Case 3: Creator creates small doc (Amount < 100) -> allowed
        await CheckCaseAsync("3-creator-create-small", creator, SpoOperations.Create, s =>
        {
            var d = s.CreateObject<QfDoc>();
            d.Title = "c3";
            d.Amount = 50;
            return d;
        }, expectedAllowed: true);

        // Case 4: Creator creates big doc (Amount >= 100) -> denied
        await CheckCaseAsync("4-creator-create-big", creator, SpoOperations.Create, s =>
        {
            var d = s.CreateObject<QfDoc>();
            d.Title = "c4";
            d.Amount = 500;
            return d;
        }, expectedAllowed: false);

        // Case 5: Clerk creates small doc (no Create grant) -> denied
        await CheckCaseAsync("5-clerk-create-small", clerk, SpoOperations.Create, s =>
        {
            var d = s.CreateObject<QfDoc>();
            d.Title = "c5";
            d.Amount = 10;
            return d;
        }, expectedAllowed: false);

        // Case 6: Clerk updates small doc keeping Amount < 100 -> allowed
        await CheckCaseAsync("6-clerk-update-small-ok", clerk, SpoOperations.Write, s =>
        {
            var d = s.Query<QfDoc>().Single(x => x.Title == "a-small");
            d.Amount = 25;
            return d;
        }, expectedAllowed: true);

        // Case 7: Clerk updates small doc raising Amount >= 100 -> denied
        await CheckCaseAsync("7-clerk-update-small-too-big", clerk, SpoOperations.Write, s =>
        {
            var d = s.Query<QfDoc>().Single(x => x.Title == "a-small");
            d.Amount = 500;
            return d;
        }, expectedAllowed: false);

        // Case 8: Clerk deletes small doc (no Delete grant) -> denied
        await CheckCaseAsync("8-clerk-delete-small", clerk, SpoOperations.Delete, s =>
        {
            var d = s.Query<QfDoc>().Single(x => x.Title == "a-small");
            s.Delete(d);
            return d;
        }, expectedAllowed: false);

        // Case 9: Reader updates shared row (only Read granted) -> denied
        await CheckCaseAsync("9-reader-update-shared", reader, SpoOperations.Write, s =>
        {
            var sh = s.Query<QfShared>().Single(x => x.Name == "shared-low");
            sh.Level = 2;
            return sh;
        }, expectedAllowed: false);

        // Case 10: Nobody (no roles / unknown external role) creates doc -> denied
        await CheckCaseAsync("10-nobody-create", nobody, SpoOperations.Create, s =>
        {
            var d = s.CreateObject<QfDoc>();
            d.Title = "c10";
            d.Amount = 10;
            return d;
        }, expectedAllowed: false);
    }

    [ConformanceFact]
    public async Task CanAsyncRefusesForeignContextAndNullArguments()
    {
        using var env1 = await MakeAsync(SecurityCase.External);
        using var env2 = await MakeAsync(SecurityCase.External);
        var foreign = env2.Security.CreateContext(new SpoExternalIdentity
        {
            UserId = "u-foreign",
            Roles = ["Wg.Manager"],
            AllowedCompanyIds = [CompanyA],
        }).WithCompany(CompanyA);

        await Assert.ThrowsAsync<ArgumentNullException>(() => env1.Security.CanAsync(null!, SpoOperations.Read, typeof(QfDoc)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => env1.Security.CanAsync(foreign, SpoOperations.Read, (Type)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => env1.Security.CanAsync(foreign, SpoOperations.Read, (SPOLiteObject)null!));

        var exType = await Assert.ThrowsAsync<SpoSecurityException>(() => env1.Security.CanAsync(foreign, SpoOperations.Read, typeof(QfDoc)));
        Assert.Equal(SpoSecurityException.ContextRefused, exType.Code);

        using var space2 = Open(env2, foreign);
        var foreignDoc = space2.CreateObject<QfDoc>();
        foreignDoc.Title = "foreign";
        foreignDoc.Amount = 10;
        var exObj = await Assert.ThrowsAsync<SpoSecurityException>(() => env1.Security.CanAsync(foreign, SpoOperations.Create, foreignDoc));
        Assert.Equal(SpoSecurityException.ContextRefused, exObj.Code);
    }

    // ---- P1.F14.4 carry-over: derived SpoUser overriding OnSavingServer/OnDeleting without calling base ----

    [ConformanceFact]
    public async Task DerivedUserOverridingSecurityHooksWithoutCallingBaseFailsClosedInWriteGate()
    {
        var definition = new SpoModelBuilder().UseSecurity(o =>
        {
            o.UserType<BypassUser>();
            o.Roles(r => r.Add("Wg.Admin").Administrative());
        }).AddModule<BypassUserModule>().Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        var security = SpoSecurity.Create(definition, factory);
        await security.SeedRolesAsync(null);

        // System ObjectSpace seeds an admin user and a target BypassUser (system bypasses write gates).
        Guid adminId, adminStamp, victimId;
        using (var sys = factory.CreateSystemObjectSpace("test"))
        {
            var admin = sys.CreateObject<BypassUser>();
            admin.UserName = "admin";
            admin.IsActive = true;
            var assign = sys.CreateObject<SpoUserRole>();
            assign.User = admin;
            assign.Role = sys.Query<SpoRole>().Single(r => r.Name == "Wg.Admin");
            assign.Company = Guid.Empty;

            var victim = sys.CreateObject<BypassUser>();
            victim.UserName = "victim";
            victim.IsActive = true;
            await sys.CommitChangesAsync();

            adminId = admin.Id;
            adminStamp = admin.SecurityStamp;
            victimId = victim.Id;
        }

        var adminCtx = await security.CreateContextAsync(null, adminId, adminStamp);

        // 1. Insert BypassUser through a non-system ObjectSpace: OnSavingServer did not call base -> denied fail-closed.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = adminCtx }))
        {
            var rogue = space.CreateObject<BypassUser>();
            rogue.UserName = "rogue";
            rogue.IsActive = true;
            var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal("SPO1168", ex.Code);
            Assert.Equal(DenialExplanation.HookBypassed, ex.ReasonCode);
            Assert.NotNull(ex.Explanation);
            Assert.Equal(typeof(BypassUser).FullName, ex.Explanation!.Entity);
        }

        // 2. Update BypassUser through a non-system ObjectSpace -> denied fail-closed.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = adminCtx }))
        {
            var victim = space.GetObjectByKey<BypassUser>(victimId)!;
            victim.Note = "tampered";
            var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal("SPO1168", ex.Code);
            Assert.Equal(DenialExplanation.HookBypassed, ex.ReasonCode);
        }

        // 3. Delete BypassUser through a non-system ObjectSpace: OnDeleting did not call base -> denied fail-closed.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = adminCtx }))
        {
            var victim = space.GetObjectByKey<BypassUser>(victimId)!;
            space.Delete(victim);
            var ex = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => space.CommitChangesAsync());
            Assert.Equal("SPO1168", ex.Code);
            Assert.Equal(DenialExplanation.HookBypassed, ex.ReasonCode);
        }
    }
}
