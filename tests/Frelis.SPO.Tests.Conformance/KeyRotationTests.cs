using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Rotation of a tenant's root key and of the data keys, and the key check (card P1.F16.3b, D-93), on every provider with the real key chain: the people of
/// <see cref="SrchPerson"/> have a key each (e-mail), the confidential <c>Plain</c> field uses the privacy key.
/// </summary>
public abstract class KeyRotationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "rotation.marker@example.test";
    private const string Secret = "rotation-secret-marker";

    private static readonly Guid TenantA = new("aaaaaaaa-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("bbbbbbbb-0000-7000-8000-0000000000b1");

    private static readonly byte[] RootOne = [.. Enumerable.Range(60, 32).Select(i => (byte)i)];
    private static readonly byte[] RootTwo = [.. Enumerable.Range(120, 32).Select(i => (byte)i)];

    // The provider of the roots: what the application's secret store holds, which a test changes after a rotation.
    private sealed class Roots(byte[] initial) : ISpoTenantKeyProvider
    {
        public byte[] Current { get; set; } = initial;

        public byte[]? GetRootKey(Guid tenantId) => (byte[])Current.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])Current.Clone());
    }

    private sealed class Recorder : ISpoTrace
    {
        public List<string> Texts { get; } = [];

        public Action<string>? OnCommand { get; set; }

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command)
        {
            Texts.Add(command.Sql + string.Join(',', command.Parameters.Select(static p => p.Name + p.Type)));
            OnCommand?.Invoke(command.Sql);
        }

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

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<SrchModule>().UseTablePrefix("kr_").UseTenantMode().UseTrace(trace);

    // A model with its own key chain: a fresh one reads the keys as the database holds them now.
    private SpoModel Model(Roots roots) => Builder().UseTenantKeys(roots, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());

    private ISpoObjectSpaceFactory Factory(Roots roots) => Db.CreateFactory(Builder().Define(), o =>
    {
        o.UseTenantKeys(roots);
        o.AllowSystemObjectSpace = true;
    });

    private ISpoObjectSpace Space(SpoModel model, Guid tenant) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));

    private static Guid[] Seed(ISpoObjectSpace space, int count, string prefix)
    {
        var ids = new Guid[count];
        for (var i = 0; i < count; i++)
        {
            var person = space.CreateObject<SrchPerson>();
            (person.Name, person.Email, person.Plain) = (prefix + i, $"{prefix}{i}.{Marker}", $"{Secret}{prefix}{i}");
            ids[i] = person.Id;
        }
        return ids;
    }

    private static void AssertReadable(ISpoObjectSpace space, Guid[] ids, string prefix)
    {
        for (var i = 0; i < ids.Length; i++)
        {
            var person = space.GetObjectByKey<SrchPerson>(ids[i])!;
            Assert.Equal($"{prefix}{i}.{Marker}", person.Email);
            Assert.Equal($"{Secret}{prefix}{i}", person.Plain);
        }
    }

    private static SpoKeyKindCheck Of(SpoKeyCheckReport report, SpoDataKeyKind kind) => report.Kinds.Single(k => k.Kind == kind);

    private static string Reason => "key rotation test";

    [ConformanceFact]
    public async Task RootRotationAndResumedDataRotationWriteOneVerifiableEntryPerPhase()
    {
        var roots = new Roots(RootOne);
        var definition = Builder().UseAudit(SpoAuditLevel.Changes).Define();
        using var factory = Db.CreateFactory(definition, options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(roots);
        });
        using (var seed = factory.CreateSystemObjectSpace("seed audit fixture", SpoTenantScope.ForTenant(TenantA)))
        {
            Seed(seed, 3, "audit");
            await seed.CommitChangesAsync();
            Assert.True((await seed.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        }

        await factory.Keys.RotateTenantRootAsync(TenantA, RootTwo, "rotate tenant root");
        roots.Current = RootTwo;
        var pending = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, "rotate subject keys",
            new SpoKeyRotationOptions { MaxBatches = 0 });
        Assert.False(pending.IsComplete);

        using var audit = factory.CreateSystemObjectSpace("verify key maintenance", SpoTenantScope.ForTenant(TenantA));
        var interrupted = await audit.Audit.Query().ByKind(SpoAuditKind.KeyRotation).ToListAsync();
        Assert.Equal(2, interrupted.Count);
        var root = Assert.Single(interrupted, entry => entry.Reason?.Contains("operation=root", StringComparison.Ordinal) == true);
        Assert.Contains("rotate tenant root", root.Reason, StringComparison.Ordinal);
        var started = Assert.Single(interrupted, entry => entry.Reason?.Contains("phase=started", StringComparison.Ordinal) == true);
        Assert.Contains("kind=Person", started.Reason, StringComparison.Ordinal);
        Assert.NotNull(started.CorrelationId);

        var options = new SpoKeyRotationOptions { ResumeOnly = true, BatchSize = 1 };
        Assert.True((await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, "finish subject keys", options)).IsComplete);
        Assert.True((await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, "resume again", options)).IsComplete);

        var entries = await audit.Audit.Query().ByKind(SpoAuditKind.KeyRotation).ToListAsync();
        Assert.Equal(3, entries.Count);
        var completed = Assert.Single(entries, entry => entry.Reason?.Contains("phase=completed", StringComparison.Ordinal) == true);
        Assert.Equal(started.CorrelationId, completed.CorrelationId);
        Assert.Contains("finish subject keys", completed.Reason, StringComparison.Ordinal);
        Assert.Contains("moved=", completed.Reason, StringComparison.Ordinal);
        Assert.All(entries, entry =>
        {
            Assert.DoesNotContain(Convert.ToBase64String(RootOne), entry.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(RootTwo), entry.Reason, StringComparison.Ordinal);
        });
        Assert.True((await audit.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        Assert.True((await audit.Audit.VerifyAsync()).IsValid);
    }

    [ConformanceFact]
    public async Task ANewFullRotationCompletesBothItsOwnStartAndAnEarlierOpenStart()
    {
        var definition = Builder().UseAudit(SpoAuditLevel.Changes).Define();
        using var factory = Db.CreateFactory(definition, options =>
        {
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(new Roots(RootOne));
        });
        using var audit = factory.CreateSystemObjectSpace("seed another rotation", SpoTenantScope.ForTenant(TenantA));
        Seed(audit, 2, "repeat");
        await audit.CommitChangesAsync();

        var paused = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, "pause this rotation",
            new SpoKeyRotationOptions { MaxBatches = 0 });
        Assert.False(paused.IsComplete);
        var finished = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, "replace the active keys again");
        Assert.True(finished.IsComplete);

        var entries = await audit.Audit.Query().ByKind(SpoAuditKind.KeyRotation).ToListAsync();
        Assert.Equal(4, entries.Count);
        foreach (var group in entries.GroupBy(entry => entry.CorrelationId))
        {
            Assert.NotNull(group.Key);
            Assert.Single(group, entry => entry.Reason?.Contains("phase=started", StringComparison.Ordinal) == true);
            Assert.Single(group, entry => entry.Reason?.Contains("phase=completed", StringComparison.Ordinal) == true);
        }
    }

    [ConformanceFact]
    public async Task RootRotationMakesTheNewRootOpenTheKeysAndTheOldOneFail()
    {
        var roots = new Roots(RootOne);
        Guid[] a;
        Guid[] b;
        using (var space = Space(Model(roots), TenantA))
        {
            a = Seed(space, 3, "a");
            await space.CommitChangesAsync();
        }
        using (var space = Space(Model(roots), TenantB))
        {
            b = Seed(space, 2, "b");
            await space.CommitChangesAsync();
        }

        using (var factory = Factory(roots))
        {
            await factory.Keys.RotateTenantRootAsync(TenantA, RootTwo, Reason);
            // The same root again is refused, and tenant B is untouched.
            roots.Current = RootTwo;
            var refused = await Assert.ThrowsAsync<SpoModelException>(() => factory.Keys.RotateTenantRootAsync(TenantA, RootTwo, Reason));
            Assert.Equal("SPO1420", refused.Code);
            await Assert.ThrowsAsync<ArgumentException>(() => factory.Keys.RotateTenantRootAsync(TenantA, new byte[16], Reason));
        }

        using (var space = Space(Model(roots), TenantA))
            AssertReadable(space, a, "a");

        // The old root no longer opens tenant A, and nothing is read or written under it.
        var old = new Roots(RootOne);
        using (var space = Space(Model(old), TenantA))
        {
            var failure = Assert.ThrowsAny<Exception>(() => space.GetObjectByKey<SrchPerson>(a[0]));
            Assert.IsType<SpoTenantKeyMismatchException>(failure);
            Assert.DoesNotContain(Convert.ToBase64String(RootOne), failure.ToString());
            Assert.DoesNotContain(Convert.ToHexString(RootTwo), failure.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        // Tenant B still has its old root.
        using (var space = Space(Model(old), TenantB))
            AssertReadable(space, b, "b");
    }

    [ConformanceFact]
    public async Task DataKeyRotationMovesEveryValueWithoutTouchingVersionsAndNewSavesUseTheNewKey()
    {
        var roots = new Roots(RootOne);
        Guid[] ids;
        long[] versions;
        DateTimeOffset[] modified;
        using (var space = Space(Model(roots), TenantA))
        {
            ids = Seed(space, 5, "p");
            await space.CommitChangesAsync();
        }
        using (var space = Space(Model(roots), TenantA))
        {
            versions = [.. ids.Select(id => space.GetObjectByKey<SrchPerson>(id)!.Version)];
            modified = [.. ids.Select(id => space.GetObjectByKey<SrchPerson>(id)!.ModifiedAt)];
        }

        using var factory = Factory(roots);
        var before = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.True(before.IsClean);
        Assert.Equal(10, before.ValuesChecked);

        var result = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new SpoKeyRotationOptions { BatchSize = 2 });
        Assert.True(result.IsComplete);
        Assert.Equal(5, result.KeysReplaced);
        Assert.Equal(5, result.ValuesMoved);
        Assert.Equal(0, result.ValuesErased);

        var privacy = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Privacy, Reason);
        Assert.True(privacy.IsComplete);
        Assert.Equal(5, privacy.ValuesMoved);

        var after = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.True(after.IsClean);
        Assert.Equal(5, Of(after, SpoDataKeyKind.Person).RetiredKeys);
        Assert.Equal(5, Of(after, SpoDataKeyKind.Person).ValuesOnActiveKeys);
        Assert.Equal(0, Of(after, SpoDataKeyKind.Person).ValuesOnRetiredKeys);

        using (var space = Space(Model(roots), TenantA))
        {
            AssertReadable(space, ids, "p");
            // The plain values did not change, so neither the version nor the modified stamp did.
            for (var i = 0; i < ids.Length; i++)
            {
                var person = space.GetObjectByKey<SrchPerson>(ids[i])!;
                Assert.Equal(versions[i], person.Version);
                Assert.Equal(modified[i], person.ModifiedAt);
            }

            // A new save uses the new keys: the person key of a changed value is the active one.
            var changed = space.GetObjectByKey<SrchPerson>(ids[0])!;
            changed.Email = "changed." + Marker;
            await space.CommitChangesAsync();
        }
        Assert.True((await factory.Keys.CheckKeysAsync(TenantA, Reason)).IsClean);

        // A second rotation of a clean tenant starts from the new keys and moves them again.
        var again = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason);
        Assert.True(again.IsComplete);
        Assert.Equal(5, again.ValuesMoved);
    }

    [ConformanceFact]
    public async Task AnInterruptedRotationLosesNothingAndResumes()
    {
        var roots = new Roots(RootOne);
        Guid[] ids;
        using (var space = Space(Model(roots), TenantA))
        {
            ids = Seed(space, 6, "r");
            await space.CommitChangesAsync();
        }

        using var factory = Factory(roots);
        // Stops after one batch: some values are on new keys, the rest on retired ones, and every one reads.
        var first = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new SpoKeyRotationOptions { BatchSize = 2, MaxBatches = 1 });
        Assert.False(first.IsComplete);
        Assert.Equal(2, first.ValuesMoved);
        using (var space = Space(Model(roots), TenantA))
            AssertReadable(space, ids, "r");
        var partial = Of(await factory.Keys.CheckKeysAsync(TenantA, Reason), SpoDataKeyKind.Person);
        Assert.Equal(2, partial.ValuesOnActiveKeys);
        Assert.Equal(4, partial.ValuesOnRetiredKeys);
        Assert.Equal(4, partial.RowsOnRetiredKeys);

        // A crash between the new keys and the first move: the keys are replaced, nothing is moved yet.
        var replaced = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Privacy, Reason, new SpoKeyRotationOptions { MaxBatches = 0 });
        Assert.False(replaced.IsComplete);
        Assert.Equal(1, replaced.KeysReplaced);
        using (var space = Space(Model(roots), TenantA))
            AssertReadable(space, ids, "r");

        // A cancelled call, in the middle of the work: whatever was moved stays moved, whatever was not stays readable.
        using (var cancel = new CancellationTokenSource())
        {
            trace.OnCommand = sql =>
            {
                if (sql.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) && sql.Contains("kr_", StringComparison.Ordinal))
                    cancel.Cancel();
            };
            try
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason,
                    new SpoKeyRotationOptions { BatchSize = 1, ResumeOnly = true }, null, cancel.Token));
            }
            finally
            {
                trace.OnCommand = null;
            }
        }
        using (var space = Space(Model(roots), TenantA))
            AssertReadable(space, ids, "r");

        var resumed = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new SpoKeyRotationOptions { ResumeOnly = true });
        Assert.True(resumed.IsComplete);
        var privacyDone = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Privacy, Reason, new SpoKeyRotationOptions { ResumeOnly = true });
        Assert.True(privacyDone.IsComplete);
        Assert.True((await factory.Keys.CheckKeysAsync(TenantA, Reason)).IsClean);
        using (var space = Space(Model(roots), TenantA))
            AssertReadable(space, ids, "r");
    }

    [ConformanceFact]
    public async Task ValuesOnDestroyedKeysAreCountedAsErasedAndNotTouched()
    {
        var roots = new Roots(RootOne);
        Guid[] ids;
        using (var space = Space(Model(roots), TenantA))
        {
            ids = Seed(space, 3, "d");
            await space.CommitChangesAsync();
        }
        // The key of the second person is destroyed, as an erasure leaves it: a tombstone without bytes.
        var rows = Db.Rows("SELECT key_id, kind, owner FROM \"kr_spo_keys\"");
        var person = rows.Single(r => Convert.ToInt32(r[1]) == 6 && ((string)r[2]!).EndsWith(ids[1].ToString("D"), StringComparison.Ordinal));
        Db.Execute($"UPDATE \"kr_spo_keys\" SET state = 3, wrapped = NULL WHERE key_id = {Db.GuidLiteral(Db.ToGuid(person[0]!))}");

        using var factory = Factory(roots);
        var check = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.Equal(1, Of(check, SpoDataKeyKind.Person).ValuesOnDestroyedKeys);
        Assert.Equal(1, Of(check, SpoDataKeyKind.Person).DestroyedKeys);

        var result = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason);
        Assert.True(result.IsComplete);
        Assert.Equal(2, result.ValuesMoved);
        Assert.Equal(1, result.ValuesErased);
        Assert.Equal(2, result.KeysReplaced);

        using var reader = Space(Model(roots), TenantA);
        Assert.True(reader.IsErased(reader.GetObjectByKey<SrchPerson>(ids[1])!));
        Assert.Equal("d0." + Marker, reader.GetObjectByKey<SrchPerson>(ids[0])!.Email);
    }

    [ConformanceFact]
    public async Task TheKeyCheckCountsAPreparedMixAndNamesUnknownKeyIds()
    {
        var roots = new Roots(RootOne);
        Guid[] ids;
        using (var space = Space(Model(roots), TenantA))
        {
            ids = Seed(space, 4, "c");
            var empty = space.CreateObject<SrchPerson>();
            (empty.Name, empty.Email, empty.Plain) = ("empty", null, null);
            await space.CommitChangesAsync();
        }

        using var factory = Factory(roots);
        // Replace the privacy key only: its four values stay on the retired key.
        await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Privacy, Reason, new SpoKeyRotationOptions { MaxBatches = 0 });
        var report = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        var privacy = Of(report, SpoDataKeyKind.Privacy);
        Assert.Equal((1, 1, 0), (privacy.ActiveKeys, privacy.RetiredKeys, privacy.DestroyedKeys));
        Assert.Equal(4, privacy.ValuesOnRetiredKeys);
        Assert.Equal(4, privacy.RowsOnRetiredKeys);
        Assert.Equal(0, privacy.ValuesOnActiveKeys);
        var person = Of(report, SpoDataKeyKind.Person);
        Assert.Equal(4, person.ActiveKeys);
        Assert.Equal(4, person.ValuesOnActiveKeys);
        Assert.Equal(8, report.ValuesChecked);
        Assert.False(report.IsClean);
        Assert.Empty(report.UnknownKeyIds);

        // A value that names a key the table does not hold.
        var model = Model(roots);
        var info = model.FindEntity(typeof(SrchPerson).FullName!)!;
        var table = info.Table.StoredTable ?? info.Table;
        using (var connection = OpenConnection(model.Provider))
        {
            var row = connection.ReadRow(table, new SpoKeyValue(TenantA, ids[0]))!;
            var emailColumn = table.Columns.ToList().FindIndex(c => c.Name == "Email");
            var forged = (byte[])((byte[])row[emailColumn]!).Clone();
            var strange = Guid.CreateVersion7();
            strange.TryWriteBytes(forged.AsSpan(1, 16), bigEndian: true, out _);
            using var transaction = connection.BeginTransaction();
            connection.Update(transaction, table, new SpoKeyValue(TenantA, ids[0]), [new SpoColumnValue("Email", forged)], null, null);
            transaction.Commit();
            var withUnknown = await factory.Keys.CheckKeysAsync(TenantA, Reason);
            Assert.Equal([strange], withUnknown.UnknownKeyIds);
            Assert.False(withUnknown.IsClean);
        }
    }

    [ConformanceFact]
    public async Task ASaveBetweenTwoBatchesWinsAndEveryRowEndsOnAnActiveKey()
    {
        var roots = new Roots(RootOne);
        Guid[] ids;
        using (var space = Space(Model(roots), TenantA))
        {
            ids = Seed(space, 8, "w");
            await space.CommitChangesAsync();
        }

        using var factory = Factory(roots);
        var first = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new SpoKeyRotationOptions { BatchSize = 2, MaxBatches = 1 });
        Assert.False(first.IsComplete);
        // Saves while the rotation is half done: one row that is moved and one that is not; the new values are written under the active keys.
        long untouchedVersion;
        using (var space = Space(Model(roots), TenantA))
        {
            untouchedVersion = space.GetObjectByKey<SrchPerson>(ids[7])!.Version;
            foreach (var index in new[] { 0, 6 })
                space.GetObjectByKey<SrchPerson>(ids[index])!.Email = "late" + index + "." + Marker;
            await space.CommitChangesAsync();
        }

        var rest = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new SpoKeyRotationOptions { BatchSize = 2, ResumeOnly = true });
        Assert.True(rest.IsComplete);
        using (var space = Space(Model(roots), TenantA))
        {
            Assert.Equal("late0." + Marker, space.GetObjectByKey<SrchPerson>(ids[0])!.Email);
            Assert.Equal("late6." + Marker, space.GetObjectByKey<SrchPerson>(ids[6])!.Email);
            Assert.Equal("w3." + Marker, space.GetObjectByKey<SrchPerson>(ids[3])!.Email);
            // The rotation did not move the version of a row it moved.
            Assert.Equal(untouchedVersion, space.GetObjectByKey<SrchPerson>(ids[7])!.Version);
        }
        Assert.True((await factory.Keys.CheckKeysAsync(TenantA, Reason)).IsClean);
    }

    [ConformanceFact]
    public async Task NoKeyOrPlainValueAppearsInATraceOrAnException()
    {
        var roots = new Roots(RootOne);
        Guid[] ids;
        using (var space = Space(Model(roots), TenantA))
        {
            ids = Seed(space, 2, "m");
            await space.CommitChangesAsync();
        }
        using var factory = Factory(roots);
        await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason);
        await factory.Keys.RotateTenantRootAsync(TenantA, RootTwo, Reason);
        await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Exception failure;
        using (var space = Space(Model(roots), TenantA))
            failure = Assert.ThrowsAny<Exception>(() => space.GetObjectByKey<SrchPerson>(ids[0]));
        var text = string.Join('\n', trace.Texts) + failure;
        foreach (var forbidden in new[] { Marker, Secret, Convert.ToBase64String(RootOne), Convert.ToBase64String(RootTwo), Convert.ToHexString(RootOne),
            Convert.ToHexString(RootTwo) })
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        // The provider still serves the old root, which no longer opens the tenant: the typed error, with no key in it.
        Assert.IsType<SpoTenantKeyMismatchException>(failure);
    }

    [ConformanceFact]
    public async Task TheCallsNeedAReasonAnAllowedKindAndAKeyProvider()
    {
        var roots = new Roots(RootOne);
        using (var space = Space(Model(roots), TenantA))
        {
            Seed(space, 1, "q");
            await space.CommitChangesAsync();
        }
        using var factory = Factory(roots);
        await Assert.ThrowsAsync<SpoModelException>(() => factory.Keys.CheckKeysAsync(TenantA, "  "));
        await Assert.ThrowsAsync<ArgumentException>(() => factory.Keys.CheckKeysAsync(Guid.Empty, Reason));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => factory.Keys.RotateDataKeysAsync(TenantA, (SpoDataKeyKind)99, Reason));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new SpoKeyRotationOptions { BatchSize = 0 }));
        Assert.DoesNotContain(SpoDataKeyKind.Person, Enumerable.Empty<SpoDataKeyKind>());
        Assert.Equal(4, Enum.GetValues<SpoDataKeyKind>().Length); // the search key is not offered
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithTheDatabaseOptionTheNewRootIsStoredInTheSameTransaction(bool withServerKey)
    {
        byte[]? server = withServerKey ? [.. Enumerable.Range(7, 32).Select(i => (byte)i)] : null;
        ISpoTenantKeyProvider Provider() => Frelis.SPO.Core.Protection.SpoTenantKeys.StoredInDatabase(server is null ? null : (ReadOnlyMemory<byte>?)server);
        using var factory = Db.CreateFactory(Builder().Define(), o =>
        {
            o.UseTenantKeys(Provider());
            o.AllowSystemObjectSpace = true;
        });
        var first = await factory.CreateTenantKeysAsync(TenantA);

        Guid[] ids;
        var model = Builder().UseTenantKeys(Provider(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        using (var space = Space(model, TenantA))
        {
            ids = Seed(space, 2, "s");
            await space.CommitChangesAsync();
        }

        // The current root comes from the table; the new one replaces it there, and the values stay readable without the application doing anything.
        await factory.Keys.RotateTenantRootAsync(TenantA, RootTwo, Reason);
        var after = Builder().UseTenantKeys(Provider(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        using (var space = Space(after, TenantA))
            AssertReadable(space, ids, "s");
        var stored = Db.Rows("SELECT root_form, root_key FROM \"kr_spo_tenant_keys\"").Single();
        Assert.Equal(withServerKey ? 2 : 1, Convert.ToInt32(stored[0]));
        if (!withServerKey)
            Assert.Equal(RootTwo, (byte[])stored[1]!);
        else
            Assert.NotEqual(RootTwo, (byte[])stored[1]!);
        Assert.NotEqual(first, RootTwo);
    }
}
