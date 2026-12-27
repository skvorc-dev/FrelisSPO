using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000f11"), SpoDataSubject]
public partial class DestPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr(Searchable = true, Normalize = SpoNormalize.TrimCaseFold)] public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }
    [SpoField(3), SpoGdpr(Retain = true, Searchable = true)] public int? Badge { get => field; set => SetPropertyValue(nameof(Badge), ref field, value); }
    [SpoField(4), SpoPrivacy] public string? Plain { get => field; set => SetPropertyValue(nameof(Plain), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000f12")]
public partial class DestOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("DestPerson-Orders")] public partial DestPerson? Person { get; set; }
    [SpoField(2), SpoGdpr(Searchable = true)] public string? ContactEmail { get => field; set => SetPropertyValue(nameof(ContactEmail), ref field, value); }
    [SpoField(3), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(4), SpoGdpr(Retain = true)] public string? CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); }
    [SpoField(5)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

public sealed class DestModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DestPerson.SpoMetadata, DestOrder.SpoMetadata];
}

/// <summary>
/// Destroying a data subject's key and a tenant's keys (card P1.F16.6, D-93): erased values read as erased, retained values stay, searchable hashes of erased
/// values are cleared, both calls are idempotent. On every provider with the real key chain.
/// </summary>
public abstract class KeyDestructionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "destroy.marker@example.test";

    private static readonly Guid TenantA = new("aaaaaaaa-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("bbbbbbbb-0000-7000-8000-0000000000b1");
    private static readonly byte[] Root = [.. Enumerable.Range(90, 32).Select(i => (byte)i)];

    private sealed class Fixed : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])Root.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])Root.Clone());
    }

    private sealed class Recorder : ISpoTrace
    {
        public List<string> Texts { get; } = [];

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command) => Texts.Add(command.Sql + string.Join(',', command.Parameters.Select(static p => p.Name + p.Type)));

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) => Texts.Add(exception.Name);

        public void Message(SpoTraceEvent id, string message) => Texts.Add(message);
    }

    private readonly Recorder trace = new();

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<DestModule>().UseTablePrefix("kd_").UseTenantMode().UseTrace(trace);

    private SpoModel Model(TimeSpan? interval = null) =>
        Builder().UseTenantKeys(new Fixed(), TimeSpan.FromMinutes(5), interval ?? TimeSpan.FromSeconds(10)).Build(NewProvider());

    private ISpoObjectSpaceFactory Factory() => Db.CreateFactory(Builder().Define(), o =>
    {
        o.UseTenantKeys(new Fixed());
        o.AllowSystemObjectSpace = true;
    });

    private ISpoObjectSpace Space(SpoModel model, Guid tenant) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));

    private async Task<(Guid[] People, Guid[] Orders)> SeedAsync(Guid tenant, string prefix)
    {
        using var space = Space(Model(), tenant);
        var people = new List<DestPerson>();
        var orders = new List<DestOrder>();
        for (var i = 0; i < 2; i++)
        {
            var person = space.CreateObject<DestPerson>();
            (person.Name, person.Email, person.Badge, person.Plain) = (prefix + i, $"{prefix}{i}.{Marker}", 100 + i, "plain-" + prefix + i);
            people.Add(person);
            var order = space.CreateObject<DestOrder>();
            (order.Person, order.ContactEmail, order.Note, order.CustomerName, order.Title) = (person, $"order.{prefix}{i}.{Marker}", "note " + prefix + i, "Name " + prefix + i, "T" + i);
            orders.Add(order);
        }
        await space.CommitChangesAsync();
        return ([.. people.Select(static p => p.Id)], [.. orders.Select(static o => o.Id)]);
    }

    private ISpoObjectSpace System(ISpoObjectSpaceFactory factory, Guid tenant) =>
        factory.CreateSystemObjectSpace("erasure test", SpoTenantScope.ForTenant(tenant));

    private static string Reason => "subject asked to be forgotten";

    [ConformanceFact]
    public async Task SubjectAndTenantKeyDestructionRecordTheirOwnTrails()
    {
        using var factory = Db.CreateFactory(Builder().UseAudit(SpoAuditLevel.Changes).UseTimeProvider(new AuditTestClock()).Define(), options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(new Fixed());
        });
        using var tenant = System(factory, TenantA);
        var subject = tenant.CreateObject<DestPerson>();
        (subject.Name, subject.Email, subject.Badge, subject.Plain) = ("subject", "subject.example", 100, "plain");
        await tenant.CommitChangesAsync();
        await tenant.PersonalData.DestroySubjectKeyAsync(subject, Reason);

        var subjectEntry = Assert.Single(await tenant.Audit.Query().ByKind(SpoAuditKind.KeyDestroyed).ToListAsync());
        Assert.Equal(DestPerson.SpoMetadata.Id.Value, subjectEntry.EntityId);
        Assert.Equal(subject.Id.ToString("D"), subjectEntry.EntityKey);
        Assert.Equal("system:erasure test", subjectEntry.Actor);
        Assert.Contains(Reason, subjectEntry.Reason, StringComparison.Ordinal);
        Assert.Empty(await tenant.Audit.Query().ByKind(SpoAuditKind.PrivacyErase).ToListAsync());
        Assert.True((await tenant.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        Assert.True((await tenant.Audit.VerifyAsync()).IsValid);

        var destroyed = await factory.Keys.DestroyTenantKeysAsync(TenantA, "tenant left");
        Assert.True(destroyed > 0);
        Assert.Equal(0, await factory.Keys.DestroyTenantKeysAsync(TenantA, "tenant left"));
        Assert.Single(await tenant.Audit.Query().ByKind(SpoAuditKind.KeyDestroyed).ToListAsync());
        var oldVerification = await tenant.Audit.VerifyAsync();
        Assert.NotEmpty(oldVerification.Findings);
        Assert.All(oldVerification.Findings, finding =>
        {
            Assert.Equal(SpoAuditVerifyFindingKind.UnknownSealingKey, finding.Kind);
            Assert.Contains("destroyed", finding.Detail, StringComparison.OrdinalIgnoreCase);
        });

        using var administrative = factory.CreateSystemObjectSpace("verify administrative key audit", SpoTenantScope.AllTenants);
        var all = await administrative.Audit.Query().ByKind(SpoAuditKind.KeyDestroyed).ToListAsync();
        var tenantEntry = Assert.Single(all, entry => entry.EntityKey == TenantA.ToString("D"));
        Assert.Equal("system:tenant left", tenantEntry.Actor);
        Assert.Null(tenantEntry.CompanyId);
        Assert.Contains($"keys_destroyed={destroyed}", tenantEntry.Reason, StringComparison.Ordinal);
        Assert.True((await administrative.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        Assert.True((await administrative.Audit.VerifyAsync()).IsValid);
    }

    [ConformanceFact]
    public async Task ASharedSubjectKeyAuditHasNoCompanyEvenWhenTheActorHasOne()
    {
        var provider = NewProvider();
        var model = Builder().UseCompanyMode().UseAudit(SpoAuditLevel.Changes, audit => audit.NoSeals())
            .UseTenantKeys(new Fixed()).Build(provider);
        var company = Guid.CreateVersion7();
        Guid subjectId;
        using (var setup = Db.OpenObjectSpace(model, SpoExecutionContext.Create(context =>
            (context.TenantId, context.CurrentCompanyId, context.UserId) = (TenantA, company, "alice"))))
        {
            var subject = setup.CreateObject<DestPerson>();
            subject.Name = "shared subject";
            await setup.CommitChangesAsync();
            subjectId = subject.Id;
        }

        // Exercise the entry writer directly. The public destruction call requires a system space covering every company.
        using var connection = provider.HasConnectionSource ? provider.Open() : provider.Open(Db.ConnectionString);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);
        var actor = SpoExecutionContext.CreateSystem(TenantA, currentCompanyId: company);
        await AuditWriter.WriteSubjectKeyDestroyedAsync(model, connection, transaction, actor, "audit shared subject",
            DestPerson.SpoMetadata, subjectId.ToString("D"), null, 1, Reason, CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        var row = Assert.Single(Db.Rows($"""
            SELECT "company_id" FROM "kd_spo_audit" WHERE "kind" = {(int)SpoAuditKind.KeyDestroyed}
            """));
        Assert.Null(row[0]);
    }

    [ConformanceFact]
    public async Task DestroyingASubjectKeyErasesTheirValuesOnEveryTableOfThePathAndClearsTheirHashes()
    {
        var (people, orders) = await SeedAsync(TenantA, "e");
        await SeedAsync(TenantB, "e");
        using var factory = Factory();

        using (var system = System(factory, TenantA))
        {
            var subject = system.GetObjectByKey<DestPerson>(people[0])!;
            await system.PersonalData.DestroySubjectKeyAsync(subject, Reason);
        }

        using (var space = Space(Model(), TenantA))
        {
            var gone = space.GetObjectByKey<DestPerson>(people[0])!;
            Assert.True(space.IsErased(gone, nameof(DestPerson.Email)));
            Assert.Null(gone.Email);
            // The retained badge stays readable and so does the confidential field; the other person is untouched.
            Assert.Equal(100, gone.Badge);
            Assert.Equal("plain-e0", gone.Plain);
            Assert.False(space.IsErased(gone, nameof(DestPerson.Badge)));
            var order = space.GetObjectByKey<DestOrder>(orders[0])!;
            Assert.True(space.IsErased(order, nameof(DestOrder.ContactEmail)));
            Assert.True(space.IsErased(order, nameof(DestOrder.Note)));
            Assert.Null(order.Note);
            Assert.Equal("Name e0", order.CustomerName);
            var kept = space.GetObjectByKey<DestPerson>(people[1])!;
            Assert.Equal($"e1.{Marker}", kept.Email);
            Assert.Equal($"order.e1.{Marker}", space.GetObjectByKey<DestOrder>(orders[1])!.ContactEmail);

            // A search by the erased e-mail finds nothing; a search by the retained field still finds the row.
            var email = $"e0.{Marker}";
            Assert.Empty(space.Query<DestPerson>().Where(p => p.Email == email).ToList());
            var orderEmail = $"order.e0.{Marker}";
            Assert.Empty(space.Query<DestOrder>().Where(o => o.ContactEmail == orderEmail).ToList());
            Assert.Equal([people[0]], space.Query<DestPerson>().Where(p => p.Badge == 100).Select(static p => p.Id).ToList());
            var keptEmail = $"e1.{Marker}";
            Assert.Single(space.Query<DestPerson>().Where(p => p.Email == keptEmail));
        }

        // Past the ObjectSpace: the cleared hashes are NULL, the retained one is not; the same rows of the other tenant keep theirs.
        var model = Model();
        Assert.Null(HashOf<DestPerson>(model, people[0], "Email__h", TenantA));
        Assert.NotNull(HashOf<DestPerson>(model, people[0], "Badge__h", TenantA));
        Assert.Null(HashOf<DestOrder>(model, orders[0], "ContactEmail__h", TenantA));
        Assert.NotNull(HashOf<DestPerson>(model, people[1], "Email__h", TenantA));

        // The key is a tombstone: no bytes, a date and the reason.
        var tombstones = Db.Rows("SELECT state, wrapped, destroyed_at, reason, kind FROM \"kd_spo_keys\"").Where(r => Convert.ToInt32(r[0]) == 3).ToList();
        var person = Assert.Single(tombstones);
        Assert.Null(person[1]);
        Assert.NotNull(person[2]);
        Assert.Equal(Reason, person[3]);
        Assert.Equal(6, Convert.ToInt32(person[4]));
    }

    private byte[]? HashOf<T>(SpoModel model, Guid id, string column, Guid tenant)
        where T : SPOLiteObject
    {
        var info = model.FindEntity(typeof(T).FullName!)!;
        var table = info.Table.StoredTable ?? info.Table;
        using var connection = OpenConnection(model.Provider);
        var row = connection.ReadRow(table, new SpoKeyValue(tenant, id)) ?? throw new InvalidOperationException("no row");
        return (byte[]?)row[table.Columns.ToList().FindIndex(c => c.Name == column)];
    }

    [ConformanceFact]
    public async Task TheCallIsIdempotentAndAValueWrittenAfterwardsGetsANewKey()
    {
        var (people, _) = await SeedAsync(TenantA, "i");
        using var factory = Factory();
        for (var i = 0; i < 2; i++)
        {
            using var system = System(factory, TenantA);
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<DestPerson>(people[0])!, Reason);
        }
        Assert.Single(Db.Rows("SELECT key_id FROM \"kd_spo_keys\" WHERE state = 3"));

        using (var space = Space(Model(), TenantA))
        {
            var person = space.GetObjectByKey<DestPerson>(people[0])!;
            Assert.True(space.IsErased(person, nameof(DestPerson.Email)));
            person.Email = "again." + Marker;
            await space.CommitChangesAsync();
        }
        using (var space = Space(Model(), TenantA))
        {
            var person = space.GetObjectByKey<DestPerson>(people[0])!;
            Assert.Equal("again." + Marker, person.Email);
            Assert.False(space.IsErased(person, nameof(DestPerson.Email)));
            var again = "again." + Marker;
            Assert.Single(space.Query<DestPerson>().Where(p => p.Email == again));
        }
        // The tombstone stays and a fresh active key exists for the person.
        Assert.Single(Db.Rows("SELECT key_id FROM \"kd_spo_keys\" WHERE state = 3"));
        Assert.True(Db.Rows("SELECT key_id FROM \"kd_spo_keys\" WHERE state = 1 AND kind = 6").Count >= 2);
    }

    [ConformanceFact]
    public async Task RetiredKeysOfTheSubjectAreDestroyedToo()
    {
        var (people, _) = await SeedAsync(TenantA, "r");
        using var factory = Factory();
        // A rotation that replaced the keys and moved nothing: every value still sits on a retired key.
        await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, "rotate", new SpoKeyRotationOptions { MaxBatches = 0 });
        using (var system = System(factory, TenantA))
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<DestPerson>(people[0])!, Reason);

        using var space = Space(Model(), TenantA);
        Assert.True(space.IsErased(space.GetObjectByKey<DestPerson>(people[0])!, nameof(DestPerson.Email)));
        Assert.Equal($"r1.{Marker}", space.GetObjectByKey<DestPerson>(people[1])!.Email);
        // Both the retired and the active key of the person are tombstones; the other person's two keys are not.
        Assert.Equal(2, Db.Rows("SELECT key_id FROM \"kd_spo_keys\" WHERE state = 3").Count);
    }

    [ConformanceFact]
    public async Task AnotherInstanceSeesTheErasureAfterItsInvalidationInterval()
    {
        var (people, _) = await SeedAsync(TenantA, "s");
        using var factory = Factory();
        var eager = Model(TimeSpan.Zero);
        var lazy = Model(TimeSpan.FromHours(1));
        using (var space = Space(eager, TenantA))
            Assert.Equal($"s0.{Marker}", space.GetObjectByKey<DestPerson>(people[0])!.Email);
        using (var space = Space(lazy, TenantA))
            Assert.Equal($"s0.{Marker}", space.GetObjectByKey<DestPerson>(people[0])!.Email);

        using (var system = System(factory, TenantA))
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<DestPerson>(people[0])!, Reason);

        // With no interval the running instance drops its cached key at once; one that has not checked yet still holds it, until its interval passes.
        using (var space = Space(eager, TenantA))
            Assert.True(space.IsErased(space.GetObjectByKey<DestPerson>(people[0])!, nameof(DestPerson.Email)));
        using (var space = Space(lazy, TenantA))
            Assert.Equal($"s0.{Marker}", space.GetObjectByKey<DestPerson>(people[0])!.Email);
    }

    [ConformanceFact]
    public async Task DestroyingATenantsKeysErasesEverythingOfThatTenantAndNothingOfAnother()
    {
        var (people, orders) = await SeedAsync(TenantA, "t");
        var (otherPeople, _) = await SeedAsync(TenantB, "t");
        using var factory = Factory();

        var destroyed = await factory.Keys.DestroyTenantKeysAsync(TenantA, "tenant left");
        Assert.True(destroyed >= 4);
        Assert.Equal(0, await factory.Keys.DestroyTenantKeysAsync(TenantA, "tenant left"));

        using (var space = Space(Model(), TenantA))
        {
            var person = space.GetObjectByKey<DestPerson>(people[0])!;
            Assert.True(space.IsErased(person, nameof(DestPerson.Email)));
            // The retained and the confidential values go too: the whole tenant is unreadable.
            Assert.True(space.IsErased(person, nameof(DestPerson.Badge)));
            Assert.True(space.IsErased(person, nameof(DestPerson.Plain)));
            Assert.True(space.IsErased(space.GetObjectByKey<DestOrder>(orders[0])!, nameof(DestOrder.CustomerName)));
            var email = $"t0.{Marker}";
            Assert.Empty(space.Query<DestPerson>().Where(p => p.Email == email).ToList());
            Assert.Empty(space.Query<DestPerson>().Where(p => p.Badge == 100).ToList());
        }
        using (var space = Space(Model(), TenantB))
        {
            var person = space.GetObjectByKey<DestPerson>(otherPeople[0])!;
            Assert.Equal($"t0.{Marker}", person.Email);
            Assert.Equal(100, person.Badge);
            var email = $"t0.{Marker}";
            Assert.Single(space.Query<DestPerson>().Where(p => p.Email == email));
        }
        // Only tenant A's rows are tombstones; the rows and their ids are still there.
        Assert.Equal(destroyed, Db.Rows("SELECT key_id FROM \"kd_spo_keys\" WHERE state = 3").Count);
        var peopleTable = Model().FindEntity(typeof(DestPerson).FullName!)!.Table;
        Assert.Equal(4, Db.Rows("SELECT * FROM \"" + (peopleTable.StoredTable ?? peopleTable).Name + "\"").Count);
    }

    [ConformanceFact]
    public async Task TheCallsRefuseWhatTheyCannotDoSafely()
    {
        var (people, orders) = await SeedAsync(TenantA, "x");
        using var factory = Factory();
        using (var user = Space(Model(), TenantA))
        {
            var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => user.PersonalData.DestroySubjectKeyAsync(user.GetObjectByKey<DestPerson>(people[0])!, Reason));
            Assert.Equal("SPO1421", failure.Code);
        }
        using (var system = System(factory, TenantA))
        {
            var subject = system.GetObjectByKey<DestPerson>(people[0])!;
            await Assert.ThrowsAsync<ArgumentException>(() => system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<DestOrder>(orders[0])!, Reason));
            await Assert.ThrowsAsync<SpoModelException>(() => system.PersonalData.DestroySubjectKeyAsync(subject, "   "));
            var fresh = system.CreateObject<DestPerson>();
            await Assert.ThrowsAsync<ArgumentException>(() => system.PersonalData.DestroySubjectKeyAsync(fresh, Reason));
        }
        await Assert.ThrowsAsync<SpoModelException>(() => factory.Keys.DestroyTenantKeysAsync(TenantA, ""));
        // Nothing was destroyed by the refused calls.
        Assert.Empty(Db.Rows("SELECT key_id FROM \"kd_spo_keys\" WHERE state = 3"));
    }

    [ConformanceFact]
    public async Task NoPlainValueOrKeyAppearsInATraceOrAnExceptionOfAnErasure()
    {
        var (people, _) = await SeedAsync(TenantA, "k");
        using var factory = Factory();
        using (var system = System(factory, TenantA))
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<DestPerson>(people[0])!, Reason);
        await factory.Keys.DestroyTenantKeysAsync(TenantA, "tenant left");
        var text = string.Join('\n', trace.Texts);
        foreach (var forbidden in new[] { Marker, "plain-k", Convert.ToBase64String(Root), Convert.ToHexString(Root) })
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
    }
}
