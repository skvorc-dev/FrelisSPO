using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum PfColor
{
    None = 0,
    Blue = 7,
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000e01"), SpoDataSubject]
public partial class PfCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
    [SpoField(3), SpoGdpr] public int Age { get => field; set => SetPropertyValue(nameof(Age), ref field, value); }
    [SpoField(4), SpoGdpr] public DateOnly? Birthday { get => field; set => SetPropertyValue(nameof(Birthday), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000e02")]
public partial class PfInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("PfCustomer-Invoices")] public partial PfCustomer? Customer { get; set; }
    [SpoField(5), SpoGdpr(Retain = true)] public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";
    [SpoField(6), SpoGdpr] public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }
    [SpoField(7)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000e03")]
public partial class PfEmployee : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(4), SpoPrivacy] public decimal Salary { get => field; set => SetPropertyValue(nameof(Salary), ref field, value); }
    [SpoField(5), SpoPrivacy] public string? Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
    [SpoField(6), SpoPrivacy] public string? Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000e04")]
public partial class PfEverything : SPOBaseObject
{
    [SpoField(1), SpoPrivacy] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2), SpoPrivacy] public int Int { get => field; set => SetPropertyValue(nameof(Int), ref field, value); }
    [SpoField(3), SpoPrivacy] public long Long { get => field; set => SetPropertyValue(nameof(Long), ref field, value); }
    [SpoField(4), SpoPrivacy] public decimal Money { get => field; set => SetPropertyValue(nameof(Money), ref field, value); }
    [SpoField(5), SpoPrivacy] public double Real { get => field; set => SetPropertyValue(nameof(Real), ref field, value); }
    [SpoField(6), SpoPrivacy] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(7), SpoPrivacy] public Guid Unique { get => field; set => SetPropertyValue(nameof(Unique), ref field, value); }
    [SpoField(8), SpoPrivacy] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(9), SpoPrivacy] public DateTime Moment { get => field; set => SetPropertyValue(nameof(Moment), ref field, value); }
    [SpoField(10), SpoPrivacy] public DateTimeOffset Offset { get => field; set => SetPropertyValue(nameof(Offset), ref field, value); }
    [SpoField(11), SpoPrivacy] public PfColor Color { get => field; set => SetPropertyValue(nameof(Color), ref field, value); }
    [SpoField(12), SpoPrivacy] public byte[]? Bytes { get => field; set => SetPropertyValue(nameof(Bytes), ref field, value); }
    [SpoField(13), SpoPrivacy] public string? NothingHere { get => field; set => SetPropertyValue(nameof(NothingHere), ref field, value); }
    [SpoField(14), SpoPrivacy] public int? NoNumber { get => field; set => SetPropertyValue(nameof(NoNumber), ref field, value); }
}

[SpoCompanyOwned, SpoDataSubject]
[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000e05")]
public partial class PfStaff : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr] public string Phone { get => field; set => SetPropertyValue(nameof(Phone), ref field, value); } = "";
    [SpoField(3), SpoPrivacy] public int Pay { get => field; set => SetPropertyValue(nameof(Pay), ref field, value); }
}

public sealed class PfCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PfStaff.SpoMetadata];
}

public sealed class PfModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PfCustomer.SpoMetadata, PfInvoice.SpoMetadata, PfEmployee.SpoMetadata, PfEverything.SpoMetadata];
}

/// <summary>
/// Protected values on the read and write path (card P1.F16.4, D-93): encrypted at the commit, opened after the read, bound to their row, erased with
/// their key, refused in queries. On every provider, with a real database and the real key chain.
/// </summary>
public abstract class ProtectedFieldTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "MARKER-the-plain-value-9f3b1c";

    private static readonly byte[] RootKey = [.. Enumerable.Range(11, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private sealed class DenySecret : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(PfEmployee.Secret) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private sealed class Recorder : ISpoTrace
    {
        public List<string> Texts { get; } = [];

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command) => Texts.Add(command.Sql + string.Join(',', command.Parameters.Select(static p => p.Name)));

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) => Texts.Add(exception.Name);

        public void Message(SpoTraceEvent id, string message) => Texts.Add(message);
    }

    [ConformanceFact]
    public void CloningAProtectedValueNeedsBothTheOptionAndReadAccess()
    {
        Guid sourceId;
        using (var seed = Space(Model()))
        {
            var employee = seed.CreateObject<PfEmployee>();
            employee.Name = "Original";
            employee.Secret = Marker;
            seed.CommitChanges();
            sourceId = employee.Id;
        }
        using (var allowed = Space(Model()))
        {
            var source = Assert.IsType<PfEmployee>(allowed.GetObjectByKey<PfEmployee>(sourceId));
            Assert.Null(allowed.Clone(source).Secret);
            Assert.Equal(Marker, allowed.Clone(source, new SpoCloneOptions { IncludeProtected = true }).Secret);
        }
        using var denied = Space(Model(access: new DenySecret()));
        var hidden = Assert.IsType<PfEmployee>(denied.GetObjectByKey<PfEmployee>(sourceId));
        Assert.Null(denied.Clone(hidden, new SpoCloneOptions { IncludeProtected = true }).Secret);
    }

    private SpoModel Model(ISpoProvider? provider = null, ISpoFieldAccess? access = null, bool subjectRequired = true, ISpoTrace? trace = null, bool tenants = false)
    {
        var builder = new SpoModelBuilder().AddModule<PfModule>().UseTablePrefix("pf_").UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10));
        if (tenants)
            builder.UseTenantMode();
        if (access is not null)
            builder.UseFieldAccess(access);
        if (!subjectRequired)
            builder.UsePersonalData(o => o.SubjectRequired(false));
        if (trace is not null)
            builder.UseTrace(trace);
        return builder.Build(provider ?? NewProvider());
    }

    private ISpoObjectSpace Space(SpoModel model, Guid? tenant = null) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));

    private static PfCustomer NewCustomer(ISpoObjectSpace space, string email = Marker)
    {
        var customer = space.CreateObject<PfCustomer>();
        customer.Name = "Alice";
        customer.Email = email;
        customer.Age = 41;
        return customer;
    }

    // The stored row of an entity, past the ObjectSpace: protected columns are bytes.
    private (SchemaTable Table, IReadOnlyList<object?> Row) Raw<T>(SpoModel model, Guid id, Guid? tenant = null)
        where T : SPOLiteObject
    {
        var info = model.FindEntity(typeof(T).FullName!)!;
        var table = info.Table.StoredTable ?? info.Table;
        using var connection = OpenConnection(model.Provider);
        var row = connection.ReadRow(table, tenant is null ? new SpoKeyValue(id) : new SpoKeyValue(tenant.Value, id));
        return (table, row ?? throw new InvalidOperationException("no row"));
    }

    private byte[]? Stored<T>(SpoModel model, Guid id, string column, Guid? tenant = null)
        where T : SPOLiteObject
    {
        var (table, row) = Raw<T>(model, id, tenant);
        return (byte[]?)row[table.Columns.ToList().FindIndex(c => c.Name == column)];
    }

    private void Overwrite<T>(SpoModel model, Guid id, string column, byte[]? bytes, Guid? tenant = null)
        where T : SPOLiteObject
    {
        var info = model.FindEntity(typeof(T).FullName!)!;
        var table = info.Table.StoredTable ?? info.Table;
        using var connection = OpenConnection(model.Provider);
        using var transaction = connection.BeginTransaction();
        connection.Update(transaction, table, tenant is null ? new SpoKeyValue(id) : new SpoKeyValue(tenant.Value, id), [new SpoColumnValue(column, bytes)], null, null);
        transaction.Commit();
    }

    private static Guid KeyIdOf(byte[] stored) => new(stored.AsSpan(1, 16), bigEndian: true);

    private static bool Contains(byte[] haystack, string marker) => haystack.AsSpan().IndexOf(Encoding.UTF8.GetBytes(marker)) >= 0;

    [ConformanceFact]
    public async Task EveryProtectedTypeSavesAndLoadsAndTheColumnsHoldBytesWithoutAPlainValue()
    {
        var model = Model();
        var moment = new DateTime(2026, 11, 27, 9, 30, 15, DateTimeKind.Utc);
        var offset = new DateTimeOffset(2026, 11, 27, 9, 30, 15, TimeSpan.FromHours(2));
        var unique = Guid.CreateVersion7();
        Guid id;
        using (var space = Space(model))
        {
            var item = space.CreateObject<PfEverything>();
            item.Text = Marker;
            item.Int = int.MinValue + 3;
            item.Long = long.MaxValue - 5;
            item.Money = 12345.6700m;
            item.Real = Math.PI;
            item.Flag = true;
            item.Unique = unique;
            item.Day = new DateOnly(2026, 11, 27);
            item.Moment = moment;
            item.Offset = offset;
            item.Color = PfColor.Blue;
            item.Bytes = Encoding.UTF8.GetBytes(Marker);
            id = item.Id;
            await space.CommitChangesAsync();
        }

        using (var space = Space(model))
        {
            var item = (await space.GetObjectByKeyAsync<PfEverything>(id))!;
            Assert.Equal((Marker, int.MinValue + 3, long.MaxValue - 5, 12345.67m, Math.PI, true), (item.Text, item.Int, item.Long, item.Money, item.Real, item.Flag));
            Assert.Equal((unique, new DateOnly(2026, 11, 27), moment, offset, PfColor.Blue), (item.Unique, item.Day, item.Moment, item.Offset, item.Color));
            Assert.Equal(Marker, Encoding.UTF8.GetString(item.Bytes!));
            Assert.Null(item.NothingHere);
            Assert.Null(item.NoNumber);
            Assert.False(space.IsErased(item));
        }

        var (table, row) = Raw<PfEverything>(model, id);
        var protectedColumns = new[] { "Text", "Int", "Long", "Money", "Real", "Flag", "Unique", "Day", "Moment", "Offset", "Color", "Bytes" };
        foreach (var name in protectedColumns)
        {
            var index = table.Columns.ToList().FindIndex(c => c.Name == name);
            Assert.Equal(SpoStorageType.Binary, table.Columns[index].StorageType);
            var bytes = Assert.IsType<byte[]>(row[index]);
            Assert.Equal(1, bytes[0]);
            Assert.False(Contains(bytes, Marker), name);
        }
        // A null value is a NULL column.
        Assert.Null(row[table.Columns.ToList().FindIndex(c => c.Name == "NothingHere")]);
        Assert.Null(row[table.Columns.ToList().FindIndex(c => c.Name == "NoNumber")]);
    }

    [ConformanceFact]
    public async Task TheSyncPathsEncryptAndDecryptToo()
    {
        var model = Model();
        Guid id;
        using (var space = Space(model))
        {
            var customer = NewCustomer(space);
            id = customer.Id;
            space.CommitChanges();
        }
        using (var space = Space(model))
        {
            Assert.Equal(Marker, space.GetObjectByKey<PfCustomer>(id)!.Email);
        }
        using (var space = Space(model))
        {
            Assert.Equal(Marker, (await space.Query<PfCustomer>().ToListAsync()).Single().Email);
            Assert.Equal(Marker, space.Query<PfCustomer>().ToList().Single().Email);
        }
    }

    [ConformanceFact]
    public async Task ACiphertextCopiedToAnotherRowOrAnotherColumnFailsOnReadWithTheTypedError()
    {
        var model = Model();
        Guid first, second;
        using (var space = Space(model))
        {
            var a = space.CreateObject<PfEmployee>();
            (a.Name, a.Secret, a.Other, a.Salary) = ("A", "first secret", "first other", 100m);
            var b = space.CreateObject<PfEmployee>();
            (b.Name, b.Secret, b.Other, b.Salary) = ("B", "second secret", "second other", 200m);
            (first, second) = (a.Id, b.Id);
            await space.CommitChangesAsync();
        }

        // The same column of another row.
        var copy = Stored<PfEmployee>(model, first, "Secret")!;
        Overwrite<PfEmployee>(model, second, "Secret", copy);
        using (var space = Space(model))
        {
            var failure = await Assert.ThrowsAsync<SpoCiphertextInvalidException>(() => space.GetObjectByKeyAsync<PfEmployee>(second));
            Assert.Equal(("SPO1316", "Secret"), (failure.Code, failure.Property));
            Assert.DoesNotContain("first secret", failure.Message, StringComparison.Ordinal);
            Assert.Equal("first secret", (await space.GetObjectByKeyAsync<PfEmployee>(first))!.Secret);
        }

        // Another column of the same row.
        Overwrite<PfEmployee>(model, second, "Secret", Stored<PfEmployee>(model, second, "Other"));
        using (var space = Space(model))
        {
            var failure = await Assert.ThrowsAsync<SpoCiphertextInvalidException>(() => space.GetObjectByKeyAsync<PfEmployee>(second));
            Assert.Equal("Secret", failure.Property);
        }
    }

    [ConformanceFact]
    public async Task ANotGrantedProtectedFieldIsNotSelectedAndNotDecrypted()
    {
        var plain = Model();
        Guid id;
        using (var space = Space(plain))
        {
            var employee = space.CreateObject<PfEmployee>();
            (employee.Name, employee.Secret, employee.Other) = ("A", "secret value", "other value");
            id = employee.Id;
            await space.CommitChangesAsync();
        }

        // The model that may read everything counts what it opens.
        using (var space = Space(plain))
            Assert.Equal("secret value", (await space.GetObjectByKeyAsync<PfEmployee>(id))!.Secret);
        var entity = typeof(PfEmployee).FullName!;
        Assert.Equal(1, plain.Protection.OpenedOf(entity, "Secret"));

        var guarded = Model(access: new DenySecret());
        using (var space = Space(guarded))
        {
            var employee = (await space.Query<PfEmployee>().ToListAsync()).Single();
            Assert.False(space.IsGranted(employee, nameof(PfEmployee.Secret)));
            Assert.Equal("other value", employee.Other);
            Assert.Throws<SpoFieldNotGrantedException>(() => employee.Secret);
        }
        Assert.Equal(0, guarded.Protection.OpenedOf(entity, "Secret"));
        Assert.Equal(1, guarded.Protection.OpenedOf(entity, "Other"));
    }

    [ConformanceFact]
    public async Task ChangingTheSubjectReferenceEncryptsTheValueAgainUnderTheNewPersonInTheSameCommit()
    {
        var model = Model();
        Guid alice, bob, invoice;
        using (var space = Space(model))
        {
            var a = NewCustomer(space, "alice@example.test");
            var b = NewCustomer(space, "bob@example.test");
            var note = space.CreateObject<PfInvoice>();
            (note.Customer, note.CustomerName, note.DeliveryNote, note.Title) = (a, "Alice", "leave at the door", "T1");
            (alice, bob, invoice) = (a.Id, b.Id, note.Id);
            await space.CommitChangesAsync();
        }
        var before = Stored<PfInvoice>(model, invoice, "DeliveryNote")!;
        var retained = Stored<PfInvoice>(model, invoice, "CustomerName")!;
        var aliceKey = KeyIdOf(Stored<PfCustomer>(model, alice, "Email")!);
        var bobKey = KeyIdOf(Stored<PfCustomer>(model, bob, "Email")!);
        // The note is under the key of its person, the retained name under the retention key.
        Assert.Equal(aliceKey, KeyIdOf(before));
        Assert.NotEqual(aliceKey, KeyIdOf(retained));

        using (var space = Space(model))
        {
            var note = (await space.GetObjectByKeyAsync<PfInvoice>(invoice))!;
            note.Customer = await space.GetObjectByKeyAsync<PfCustomer>(bob);
            await space.CommitChangesAsync();
        }

        var after = Stored<PfInvoice>(model, invoice, "DeliveryNote")!;
        Assert.NotEqual(before, after);
        Assert.Equal(bobKey, KeyIdOf(after));
        // What is retained does not move with the person.
        Assert.Equal(retained, Stored<PfInvoice>(model, invoice, "CustomerName"));
        using (var space = Space(model))
            Assert.Equal("leave at the door", (await space.GetObjectByKeyAsync<PfInvoice>(invoice))!.DeliveryNote);
    }

    [ConformanceFact]
    public async Task AfterTheKeyIsDestroyedTheValueReadsEmptyAndFlaggedAndAnUnrelatedSaveLeavesTheColumnAlone()
    {
        var model = Model();
        Guid id;
        using (var space = Space(model))
        {
            var customer = NewCustomer(space);
            customer.Birthday = new DateOnly(1985, 3, 9);
            id = customer.Id;
            await space.CommitChangesAsync();
        }
        var emailBytes = Stored<PfCustomer>(model, id, "Email")!;
        var key = KeyIdOf(emailBytes);
        using (var space = Space(model))
        {
            // Destroyed through the store directly, as the card says.
            Assert.True(await space.ExecuteInTransactionAsync(_ => ((SpoObjectSpace)space).RunInBlockOnKeyChainAsync(
                (chain, connection, transaction, savepoint, tenant, ct) => chain.DestroyAsync(true, connection, transaction, savepoint, tenant, key, "erasure request", ct).AsTask(),
                CancellationToken.None)));
        }

        using (var space = Space(model))
        {
            var customer = (await space.GetObjectByKeyAsync<PfCustomer>(id))!;
            Assert.Null(customer.Email);
            Assert.Equal(0, customer.Age);
            Assert.Null(customer.Birthday);
            Assert.True(space.IsErased(customer));
            Assert.True(space.IsErased(customer, nameof(PfCustomer.Email)));
            Assert.True(space.IsErased(customer, nameof(PfCustomer.Age)));
            Assert.False(space.IsErased(customer, nameof(PfCustomer.Name)));
            Assert.Equal("Alice", customer.Name);

            // A save of an unrelated field does not touch the erased columns.
            customer.Name = "Alice B.";
            await space.CommitChangesAsync();
            Assert.Equal(emailBytes, Stored<PfCustomer>(model, id, "Email"));
            Assert.True(space.IsErased(customer, nameof(PfCustomer.Email)));

            // A new value is written under a new key and reads back; the others stay erased.
            customer.Email = "new@example.test";
            Assert.False(space.IsErased(customer, nameof(PfCustomer.Email)));
            await space.CommitChangesAsync();
            Assert.False(space.IsErased(customer, nameof(PfCustomer.Email)));
            Assert.True(space.IsErased(customer, nameof(PfCustomer.Age)));
        }
        var written = Stored<PfCustomer>(model, id, "Email")!;
        Assert.NotEqual(emailBytes, written);
        Assert.NotEqual(key, KeyIdOf(written));
        using (var space = Space(model))
        {
            var customer = (await space.GetObjectByKeyAsync<PfCustomer>(id))!;
            Assert.Equal("new@example.test", customer.Email);
            Assert.False(space.IsErased(customer, nameof(PfCustomer.Email)));
            Assert.True(space.IsErased(customer, nameof(PfCustomer.Age)));
            Assert.Equal("Alice B.", customer.Name);
        }
    }

    [ConformanceFact]
    public async Task AnErasedValueIsCopiedAsErasedInAChildAndIsNeverMergedBackUnlessTheChildWritesIt()
    {
        var model = Model();
        Guid id;
        using (var seed = Space(model))
        {
            id = NewCustomer(seed).Id;
            await seed.CommitChangesAsync();
        }
        var emailBytes = Stored<PfCustomer>(model, id, "Email")!;
        using (var admin = Space(model))
        {
            Assert.True(await admin.ExecuteInTransactionAsync(_ => ((SpoObjectSpace)admin).RunInBlockOnKeyChainAsync(
                (chain, connection, transaction, savepoint, tenant, ct) => chain.DestroyAsync(true, connection, transaction, savepoint, tenant, KeyIdOf(emailBytes), "erasure request", ct).AsTask(),
                CancellationToken.None)));
        }

        using var parent = Space(model);
        var customer = (await parent.GetObjectByKeyAsync<PfCustomer>(id))!;
        Assert.True(parent.IsErased(customer, nameof(PfCustomer.Email)));
        using var child = parent.CreateNestedObjectSpace();
        var copy = child.GetObject(customer);
        Assert.True(child.IsErased(copy, nameof(PfCustomer.Email)));
        Assert.Null(copy.Email);
        Assert.False(child.IsErased(copy, nameof(PfCustomer.Name)));

        // An unrelated change merges; the erased value is not part of it, and the parent keeps it erased.
        copy.Name = "Alice B.";
        await child.CommitChangesAsync();
        Assert.Equal("Alice B.", customer.Name);
        Assert.True(parent.IsErased(customer, nameof(PfCustomer.Email)));
        await parent.CommitChangesAsync();
        Assert.Equal(emailBytes, Stored<PfCustomer>(model, id, "Email"));

        // A new value written in the child is a real change: it merges, and the value is not erased any more.
        copy.Email = "new@example.test";
        Assert.False(child.IsErased(copy, nameof(PfCustomer.Email)));
        await child.CommitChangesAsync();
        Assert.Equal("new@example.test", customer.Email);
        Assert.False(parent.IsErased(customer, nameof(PfCustomer.Email)));
        await parent.CommitChangesAsync();
        Assert.NotEqual(emailBytes, Stored<PfCustomer>(model, id, "Email"));
    }

    [ConformanceFact]
    public async Task AProtectedFieldInWhereOrderByGroupByASumOrAFilterIsATypedErrorThatNamesTheProperty()
    {
        var model = Model();
        using var space = Space(model);
        NewCustomer(space);
        var employee = space.CreateObject<PfEmployee>();
        (employee.Name, employee.Salary) = ("A", 10m);
        await space.CommitChangesAsync();

        static void Refused(Action action, string property)
        {
            var failure = Assert.Throws<SpoQueryNotSupportedException>(action);
            Assert.Equal("SPO1013", failure.Code);
            Assert.Contains(property, failure.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Marker, failure.Message, StringComparison.Ordinal);
        }

        Refused(() => space.Query<PfCustomer>().Where(c => c.Email == Marker).ToList(), "Email");
        Refused(() => space.Query<PfCustomer>().Where(c => c.Age > 3).ToList(), "Age");
        Refused(() => space.Query<PfCustomer>().OrderBy(c => c.Email).ToList(), "Email");
        Refused(() => space.Query<PfCustomer>().GroupBy(c => c.Email).Select(g => g.Key).ToList(), "Email");
        Refused(() => space.Query<PfEmployee>().Sum(e => e.Salary), "Salary");
        Refused(() => space.Query<PfCustomer>().Select(c => c.Email).ToList(), "Email");
        Refused(() => space.Query<PfCustomer>().Where(SpoFilter.Parse<PfCustomer>("Email eq 'x'")).ToList(), "Email");
        Refused(() => space.Query<PfCustomer>().OrderBy("Email").ToList(), "Email");
        Refused(() => space.Query<PfInvoice>().Where(i => i.Customer!.Email == "x").ToList(), "Email");
        Refused(() => space.FindObject<PfCustomer>(c => c.Email == Marker), "Email");
        // An unprotected field and the whole entity are fine.
        Assert.Single(space.Query<PfCustomer>().Where(c => c.Name == "Alice").ToList());
        Assert.Single(space.Query<PfCustomer>().Select(c => c.Name).ToList());
        Assert.Equal(Marker, space.Query<PfCustomer>().ToList().Single().Email);
    }

    [ConformanceFact]
    public async Task APersonalValueWithoutASubjectIsATypedErrorBeforeAnyStatementUnlessTheModelAllowsIt()
    {
        var model = Model();
        Guid id;
        using (var space = Space(model))
        {
            var note = space.CreateObject<PfInvoice>();
            (note.CustomerName, note.DeliveryNote, note.Title) = ("Anonymous", Marker, "T");
            id = note.Id;
            var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
            Assert.Equal((SpoObjectSpaceException.SubjectMissing, "SPO1335"), (failure.Code, "SPO1335"));
            Assert.Contains("DeliveryNote", failure.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Marker, failure.Message, StringComparison.Ordinal);
        }
        // Nothing was written, not even the retained name, and no key was made.
        using (var connection = OpenConnection(model.Provider))
            Assert.Equal(0, connection.Count(new SpoQuery(model.FindEntity(typeof(PfInvoice).FullName!)!.Table, null, [], null, null)));
        Assert.Equal(0, KeyRows(model));

        // With the requirement off the value goes under the unattributed key.
        var relaxed = Model(subjectRequired: false);
        using (var space = Space(relaxed))
        {
            var note = space.CreateObject<PfInvoice>();
            (note.CustomerName, note.DeliveryNote, note.Title) = ("Anonymous", Marker, "T");
            id = note.Id;
            await space.CommitChangesAsync();
        }
        Assert.False(Contains(Stored<PfInvoice>(relaxed, id, "DeliveryNote")!, Marker));
        using (var space = Space(relaxed))
            Assert.Equal(Marker, (await space.GetObjectByKeyAsync<PfInvoice>(id))!.DeliveryNote);
    }

    private long KeyRows(SpoModel model)
    {
        using var connection = OpenConnection(model.Provider);
        return connection.Count(new SpoQuery(model.KeyTable!, null, [], null, null));
    }

    [ConformanceFact]
    public async Task ARolledBackBlockLeavesNoKeyBehindAndTheNextSaveOfTheSamePersonWorks()
    {
        var model = Model();
        var id = Guid.CreateVersion7();
        using (var space = Space(model))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync<int>(async _ =>
            {
                var customer = space.CreateObject<PfCustomer>(id);
                (customer.Name, customer.Email) = ("Alice", Marker);
                await space.CommitChangesAsync();
                throw new InvalidOperationException("rolled back by the test");
            }));
        }
        Assert.Equal(0, KeyRows(model));

        // The key the block made must not be in the shared cache: this save makes a new one, and the value reads back.
        using (var space = Space(model))
        {
            var customer = space.CreateObject<PfCustomer>(id);
            (customer.Name, customer.Email) = ("Alice", Marker);
            await space.CommitChangesAsync();
        }
        using (var space = Space(model))
            Assert.Equal(Marker, (await space.GetObjectByKeyAsync<PfCustomer>(id))!.Email);
        Assert.Equal(1, KeyRows(model));
    }

    [ConformanceFact]
    public async Task TwoCommitsInOneBlockShareTheKeyOfAPersonAndTheBlockPublishesItOnCommit()
    {
        var model = Model();
        Guid id;
        using (var space = Space(model))
        {
            id = await space.ExecuteInTransactionAsync(async _ =>
            {
                var customer = NewCustomer(space);
                await space.CommitChangesAsync();
                customer.Email = "second@example.test";
                await space.CommitChangesAsync();
                return customer.Id;
            });
        }
        Assert.Equal(1, KeyRows(model));
        using (var space = Space(model))
            Assert.Equal("second@example.test", (await space.GetObjectByKeyAsync<PfCustomer>(id))!.Email);
    }

    [ConformanceFact]
    public async Task NoPlainValueAndNoCiphertextAppearsInTracesErrorsOrTheTextOfAQuery()
    {
        var recorder = new Recorder();
        var model = Model(trace: recorder);
        var messages = new List<string>();
        Guid id;
        using (var space = Space(model))
        {
            // A failing save ...
            var note = space.CreateObject<PfInvoice>();
            (note.CustomerName, note.DeliveryNote) = (Marker, Marker);
            messages.Add((await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync())).Message);
            space.Delete(note);
            // ... and a passing one.
            var customer = NewCustomer(space);
            id = customer.Id;
            await space.CommitChangesAsync();
            messages.Add(space.Query<PfCustomer>().Where(c => c.Name == "Alice").ToSqlString().ToString());
        }
        var bytes = Stored<PfCustomer>(model, id, "Email")!;
        messages.AddRange(recorder.Texts);

        foreach (var text in messages)
        {
            Assert.DoesNotContain(Marker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexString(bytes), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToBase64String(bytes), text, StringComparison.Ordinal);
        }
        Assert.NotEmpty(recorder.Texts);
    }

    [ConformanceFact]
    public async Task ACiphertextOfOneTenantDoesNotOpenInAnother()
    {
        var model = Model(tenants: true);
        var (one, two) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Guid first, second;
        using (var space = Space(model, one))
        {
            var customer = NewCustomer(space);
            first = customer.Id;
            await space.CommitChangesAsync();
        }
        using (var space = Space(model, two))
        {
            var customer = NewCustomer(space, "other@example.test");
            second = customer.Id;
            await space.CommitChangesAsync();
        }

        Overwrite<PfCustomer>(model, second, "Email", Stored<PfCustomer>(model, first, "Email", one), two);
        using (var space = Space(model, two))
            await Assert.ThrowsAnyAsync<Exception>(() => space.GetObjectByKeyAsync<PfCustomer>(second));
        using (var space = Space(model, one))
            Assert.Equal(Marker, (await space.GetObjectByKeyAsync<PfCustomer>(first))!.Email);
    }

    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000002ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000002cb");

    [ConformanceFact]
    public async Task ACompanyOwnedValueIsEncryptedUnderTheCompanyChosenWithSetCompanyOfAndOnlyThatCompanyReadsIt()
    {
        var model = new SpoModelBuilder().AddModule<PfCompanyModule>().UseCompanyMode().UseTablePrefix("pc_")
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        ISpoObjectSpace As(Guid current, params Guid[] also) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.CurrentCompanyId = current;
            foreach (var company in also)
                b.ActiveCompanyIds.Add(company);
        }));

        using (var space = As(CompanyA, CompanyB))
        {
            var staff = space.CreateObject<PfStaff>(1);
            // The first guess is company A; the object is moved before its first save, so the value is bound to B only.
            space.SetCompanyOf(staff, CompanyB);
            (staff.Name, staff.Phone, staff.Pay) = ("Eve", Marker, 4200);
            await space.CommitChangesAsync();
        }

        using (var space = As(CompanyB))
        {
            var staff = (await space.GetObjectByKeyAsync<PfStaff>(1))!;
            Assert.Equal((Marker, 4200), (staff.Phone, staff.Pay));
            Assert.Equal(CompanyB, space.GetCompanyOf(staff));
        }
        using (var space = As(CompanyA))
            Assert.Null(await space.GetObjectByKeyAsync<PfStaff>(1));
        // The company key (under the root), the key of the person and the privacy key under it.
        Assert.Equal(3, KeyRows(model));
    }

    [ConformanceFact]
    public void AKeyMadeInATransactionTheApplicationRolledBackIsNotUsedByLaterSaves()
    {
        SpoModel Build() => new SpoModelBuilder().AddModule<PfModule>().UseTenantKeys(new FixedRoot()).Build(NewProvider());
        var model = Build();
        Db.OpenObjectSpace(model).Dispose();
        using (var app = Db.OpenApplicationConnection())
        {
            app.Begin();
            using (var space = app.OpenObjectSpace(model, true, SpoExecutionContext.Empty))
            {
                var first = space.CreateObject<PfEmployee>();
                first.Secret = "in the application's transaction";
                space.CommitChanges();
                first.Other = "a second commit finds the key of the first";
                space.CommitChanges();
            }
            app.Rollback();
        }

        Guid id;
        using (var space = Db.OpenObjectSpace(model))
        {
            var employee = space.CreateObject<PfEmployee>();
            employee.Secret = "kept";
            space.CommitChanges();
            id = employee.Id;
        }

        using var other = Db.OpenObjectSpace(Build()); // another instance, with no key in its cache
        Assert.Equal("kept", other.GetObjectByKey<PfEmployee>(id)!.Secret);
    }
}
