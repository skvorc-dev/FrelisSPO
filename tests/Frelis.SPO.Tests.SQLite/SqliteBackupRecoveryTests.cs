using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SqliteBackupRecoveryTests
{
    [Fact]
    public async Task AnOlderSnapshotNeedsTheExternalRecoveryRecordBeforeReopening()
    {
        using var source = new SqliteDatabase();
        using var restored = new SqliteDatabase();
        const string privateValue = "synthetic restore subject";
        var root = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using var live = Factory(source, root);
        await live.MigrateAsync();

        Guid subjectId;
        await using (var seed = live.CreateSystemObjectSpace("seed recovery fixture"))
        {
            var subject = seed.CreateObject<AuditPromiseDoc>();
            subject.FullName = privateValue;
            subjectId = subject.Id;
            var invoice = NewInvoice(seed);
            await seed.CommitChangesAsync();
            Assert.Equal(1L, invoice.Number);
            Assert.True((await seed.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        }
        var backedUpTip = AuditTip(source);
        using (var database = new SqliteConnection(source.ConnectionString))
        using (var copy = new SqliteConnection(restored.ConnectionString))
        {
            database.Open();
            copy.Open();
            database.BackupDatabase(copy);
        }

        long lastIssued;
        await using (var later = live.CreateSystemObjectSpace("work after the backup"))
        {
            var invoice = NewInvoice(later);
            await later.CommitChangesAsync();
            lastIssued = invoice.Number;
            Assert.Equal(2L, lastIssued);
            var erased = await later.PersonalData.EraseSubjectAsync<AuditPromiseDoc>(subjectId, "synthetic erasure");
            Assert.True(erased.KeysDestroyed > 0);
            Assert.True((await later.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        }
        await using (var check = live.CreateSystemObjectSpace("verify live erasure"))
        {
            var erased = Assert.IsType<AuditPromiseDoc>(await check.GetObjectByKeyAsync<AuditPromiseDoc>(subjectId));
            Assert.True(check.IsErased(erased, nameof(AuditPromiseDoc.FullName)));
        }
        Assert.Equal(lastIssued + 1, NextInvoiceNumber(source));
        var liveTip = AuditTip(source);
        Assert.True(liveTip.SealNumber > backedUpTip.SealNumber);

        using var recovery = Factory(restored, root);
        await using (var check = recovery.CreateSystemObjectSpace("check the isolated restore"))
        {
            Assert.True((await check.Audit.VerifyAsync()).IsValid);
            Assert.Equal(backedUpTip, AuditTip(restored));
            Assert.NotEqual(liveTip, AuditTip(restored));
            var subject = Assert.IsType<AuditPromiseDoc>(await check.GetObjectByKeyAsync<AuditPromiseDoc>(subjectId));
            Assert.Equal(privateValue, subject.FullName);
            var numbers = await check.CheckNumbersAsync<SaInvoice>(invoice => invoice.Number);
            Assert.Equal(1, numbers.SeriesChecked);
            Assert.False(numbers.HasCountersBehind);
            Assert.Empty(numbers.Entries);
            Assert.Equal(lastIssued, NextInvoiceNumber(restored));
        }

        // The subject ID and last issued number came from outside this restored database.
        await using (var reconcile = recovery.CreateSystemObjectSpace("reconcile recovery record"))
        {
            var erased = await reconcile.PersonalData.EraseSubjectAsync<AuditPromiseDoc>(subjectId, "reapply recorded erasure");
            Assert.True(erased.KeysDestroyed > 0);
            await reconcile.SetNextNumberAsync(SaInvoice.NumberSeries("recovery", 2026), lastIssued + 1);
            var invoice = NewInvoice(reconcile);
            await reconcile.CommitChangesAsync();
            Assert.Equal(lastIssued + 1, invoice.Number);
            Assert.True((await reconcile.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        }
        await using var verify = recovery.CreateSystemObjectSpace("verify reconciled restore");
        Assert.True((await verify.Audit.VerifyAsync()).IsValid);
        var recovered = Assert.IsType<AuditPromiseDoc>(await verify.GetObjectByKeyAsync<AuditPromiseDoc>(subjectId));
        Assert.True(verify.IsErased(recovered, nameof(AuditPromiseDoc.FullName)));
    }

    private static ISpoObjectSpaceFactory Factory(SqliteDatabase database, string root) => database.CreateFactory(
        new SpoModelBuilder().AddModule<AuditPromiseModule>().AddModule<SequentialModule>()
            .UseAudit(SpoAuditLevel.Changes, options => options.SealInterval(TimeSpan.FromDays(1))).Define(),
        options =>
        {
            options.SchemaMode = SpoSchemaMode.RequireCurrent;
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(SpoTenantKeys.FromConfiguration(tenant => tenant == Guid.Empty ? root : null));
        });

    private static SaInvoice NewInvoice(ISpoObjectSpace space)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status) = ("recovery", 2026, 2);
        return invoice;
    }

    private static long NextInvoiceNumber(SqliteDatabase database)
    {
        var row = Assert.Single(database.Rows("""
            SELECT "next_value" FROM "spo_sequence" WHERE "field_no" = 4 AND "series_key" LIKE '%recovery%'
            """));
        return Assert.IsType<long>(row[0]);
    }

    private static (long SealNumber, long ToSequence, string SealHash) AuditTip(SqliteDatabase database)
    {
        var row = Assert.Single(database.Rows("""
            SELECT "seal_number", "to_seq", "seal_hash" FROM "spo_audit_seal" ORDER BY "seal_number" DESC LIMIT 1
            """));
        return (Assert.IsType<long>(row[0]), Assert.IsType<long>(row[1]), Convert.ToHexString(Assert.IsType<byte[]>(row[2])));
    }
}
