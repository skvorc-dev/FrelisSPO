using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum AuditOrderStatus
{
    Draft = 0,
    Approved = 1,
    Closed = 2,
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001541")]
public sealed partial class AuditValCustomer : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001542")]
public sealed partial class AuditValInvoice : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoPrecision(18, 2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public bool Paid { get => field; set => SetPropertyValue(nameof(Paid), ref field, value); }
    [SpoField(4)] public DateTime IssuedAt { get => field; set => SetPropertyValue(nameof(IssuedAt), ref field, value); }
    [SpoField(5)] public AuditOrderStatus Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }
    [SpoField(6), SpoAuditMask, SpoMaxLength(100)] public string CardNumber { get => field; set => SetPropertyValue(nameof(CardNumber), ref field, value); } = "";
    [SpoField(7), SpoAuditExclude, SpoMaxLength(200)] public string SecretNote { get => field; set => SetPropertyValue(nameof(SecretNote), ref field, value); } = "";
    [SpoField(8)] public byte[]? Attachment { get => field; set => SetPropertyValue(nameof(Attachment), ref field, value); }
    [SpoField(9)] public string? LongText { get => field; set => SetPropertyValue(nameof(LongText), ref field, value); }
    [SpoField(10), SpoAssociation("AuditValInvoice_Customer")] public partial AuditValCustomer? Customer { get; set; }
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001543")]
public sealed partial class AuditValHardDoc : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(100)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
}

public sealed class AuditValuesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        AuditValCustomer.SpoMetadata,
        AuditValInvoice.SpoMetadata,
        AuditValHardDoc.SpoMetadata,
    ];
}

/// <summary>
/// Conformance tests for level Values: old/new invariant formatting, Create/Update/Delete/Purge coverage,
/// treatments (Plain, Mask, Exclude, Hash), references, and injection-safe parameterized storage (D-92, card P1.F15.4).
/// </summary>
public abstract class AuditValuesTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    [ConformanceFact]
    public async Task AOneCentUpdateAtTheDeclaredLimitKeepsBothAuditValuesExact()
    {
        const decimal before = 9_999_999_999_999_999.98m;
        const decimal after = 9_999_999_999_999_999.99m;
        const string reason = "verify decimal history";
        var definition = new SpoModelBuilder().AddModule<AuditValuesModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger })
            .UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options => options.AllowSystemObjectSpace = true));
        await factory.ActivateAsync();

        Guid id;
        using (var write = factory.CreateSystemObjectSpace(reason))
        {
            var invoice = write.CreateObject<AuditValInvoice>();
            invoice.Code = "EXACT";
            invoice.IssuedAt = DateTime.UnixEpoch;
            invoice.Total = before;
            await write.CommitChangesAsync();
            id = invoice.Id;
        }

        using (var update = factory.CreateSystemObjectSpace(reason))
        {
            var invoice = (await update.GetObjectByKeyAsync<AuditValInvoice>(id))!;
            Assert.Equal(before, invoice.Total);
            invoice.Total += 0.01m;
            Assert.Single((await update.CommitChangesAsync()).Updated);
        }

        using var read = factory.CreateSystemObjectSpace(reason);
        var saved = (await read.GetObjectByKeyAsync<AuditValInvoice>(id))!;
        Assert.Equal(after, saved.Total);
        var entry = Assert.Single(await read.Audit.ForObjectAsync(saved), candidate => candidate.Kind == SpoAuditKind.Update);
        var change = Assert.Single(entry.Values, value => value.FieldName == nameof(AuditValInvoice.Total));
        Assert.Equal(("9999999999999999.98", "9999999999999999.99"), (change.OldValue, change.NewValue));
    }

    [ConformanceFact]
    public async Task CreateUpdateHardDeleteAndTreatmentsWriteExpectedValueRows()
    {
        var provider = NewProvider();
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var definition = new SpoModelBuilder()
            .AddModule<AuditValuesModule>()
            .UseAudit(SpoAuditLevel.Values, a => a.NoSeals())
            .UseTimeProvider(clock)
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        var ctx = SpoExecutionContext.Create(b => b.UserId = "auditor");

        var fileBytes = Encoding.UTF8.GetBytes("invoice-pdf-payload-001");
        var plainSha256 = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
        var hostileText = "O'Brien; DROP TABLE spo_audit; -- /* comment */ " + new string('x', 10_000);
        var issuedUtc = new DateTime(2026, 5, 10, 8, 30, 0, DateTimeKind.Utc);

        Guid customerId;
        Guid invoiceId;
        Guid hardId;

        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var cust = space.CreateObject<AuditValCustomer>();
            cust.Name = "Acme";

            var inv = space.CreateObject<AuditValInvoice>();
            inv.Code = "INV-1";
            inv.Total = 123.45m;
            inv.Paid = true;
            inv.IssuedAt = issuedUtc;
            inv.Status = AuditOrderStatus.Approved;
            inv.CardNumber = "4111-2222-3333-1234";
            inv.SecretNote = "TOP_SECRET_EXCLUDED_VALUE";
            inv.Attachment = fileBytes;
            inv.LongText = hostileText;
            inv.Customer = cust;

            var hard = space.CreateObject<AuditValHardDoc>();
            hard.Title = "DocA";
            hard.Count = 7;

            await space.CommitChangesAsync();
            customerId = cust.Id;
            invoiceId = inv.Id;
            hardId = hard.Id;
        }

        // Verify Plain invariant formatting on Create.
        Assert.Equal("123.45", Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'Total'"));
        Assert.Equal("true", Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'Paid'"));
        Assert.Equal("Approved", Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'Status'"));
        Assert.Equal(issuedUtc.ToString("O", CultureInfo.InvariantCulture), Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'IssuedAt'"));
        Assert.Equal(customerId.ToString("D"), Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'Customer'"));

        // Hostile / 10,000-char string stored verbatim.
        Assert.Equal(hostileText, Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'LongText'"));

        // Mask: hint is ****1234, new_value is ciphertext (does not contain plaintext), key_id is set.
        var cardHint = Text($"SELECT \"new_hint\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'CardNumber'");
        var cardCipher = Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'CardNumber'");
        Assert.Equal("****1234", cardHint);
        Assert.NotNull(cardCipher);
        // The full plaintext, not a 4-digit fragment: a short digit run can appear in base64 ciphertext by chance.
        Assert.DoesNotContain("4111-2222-3333-1234", cardCipher!, StringComparison.Ordinal);
        Assert.DoesNotContain("4111222233331234", cardCipher!, StringComparison.Ordinal);
        // A formatted prefix that, with the hint's last group, would give the whole number; hyphens cannot occur in base64.
        Assert.DoesNotContain("4111-2222-3333", cardCipher!, StringComparison.Ordinal);
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'CardNumber' AND \"key_id\" IS NOT NULL"));

        // Exclude: row exists to mark field changed, but no value or hint.
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'SecretNote' AND \"old_value\" IS NULL AND \"new_value\" IS NULL AND \"old_hint\" IS NULL AND \"new_hint\" IS NULL"));

        // Hash: size + keyed HMAC-SHA256, differing from plain SHA-256 of the same bytes.
        var hashValue = Text($"SELECT \"new_value\" FROM \"{AuditTables.ValueName}\" WHERE \"field_name\" = 'Attachment'");
        Assert.NotNull(hashValue);
        Assert.StartsWith($"{fileBytes.Length}:", hashValue!, StringComparison.Ordinal);
        Assert.DoesNotContain(plainSha256, hashValue!, StringComparison.Ordinal);

        // Update ONLY Total: exactly 1 value row added for this Update entry, with old=123.45 and new=200.50.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var inv = (await space.GetObjectByKeyAsync<AuditValInvoice>(invoiceId))!;
            inv.Total = 200.50m;
            await space.CommitChangesAsync();
        }
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\" v JOIN \"{AuditTables.AuditName}\" a ON a.\"id\" = v.\"audit_id\" WHERE a.\"kind\" = {(int)SpoAuditKind.Update}"));
        Assert.Equal("123.45", Text($"SELECT v.\"old_value\" FROM \"{AuditTables.ValueName}\" v JOIN \"{AuditTables.AuditName}\" a ON a.\"id\" = v.\"audit_id\" WHERE a.\"kind\" = {(int)SpoAuditKind.Update}"));
        Assert.Equal("200.50", Text($"SELECT v.\"new_value\" FROM \"{AuditTables.ValueName}\" v JOIN \"{AuditTables.AuditName}\" a ON a.\"id\" = v.\"audit_id\" WHERE a.\"kind\" = {(int)SpoAuditKind.Update}"));

        // Hard delete writes all fields as old_value (new_value NULL).
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var hard = (await space.GetObjectByKeyAsync<AuditValHardDoc>(hardId))!;
            space.Delete(hard);
            await space.CommitChangesAsync();
        }
        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ValueName}\" v JOIN \"{AuditTables.AuditName}\" a ON a.\"id\" = v.\"audit_id\" WHERE a.\"kind\" = {(int)SpoAuditKind.Delete} AND v.\"new_value\" IS NULL"));
        Assert.Equal("DocA", Text($"SELECT v.\"old_value\" FROM \"{AuditTables.ValueName}\" v JOIN \"{AuditTables.AuditName}\" a ON a.\"id\" = v.\"audit_id\" WHERE a.\"kind\" = {(int)SpoAuditKind.Delete} AND v.\"field_name\" = 'Title'"));
        Assert.Equal("7", Text($"SELECT v.\"old_value\" FROM \"{AuditTables.ValueName}\" v JOIN \"{AuditTables.AuditName}\" a ON a.\"id\" = v.\"audit_id\" WHERE a.\"kind\" = {(int)SpoAuditKind.Delete} AND v.\"field_name\" = 'Count'"));
        // Every entry has a non-null entry_hash (P1.F15.12).
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"entry_hash\" IS NULL"));
    }
}
