using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>What the hooks of the apply test entities do in the running test.</summary>
public static class XaScript
{
    private static readonly AsyncLocal<Action<XaItem, SpoSavingContext>?> ServerHook = new();
    private static readonly AsyncLocal<Action<XaItem, SpoSavingContext>?> SavingHook = new();

    /// <summary>Called by <c>OnSavingServer</c>.</summary>
    public static Action<XaItem, SpoSavingContext>? Server
    {
        get => ServerHook.Value;
        set => ServerHook.Value = value;
    }

    /// <summary>Called by <c>OnSaving</c>, which runs on the server side only.</summary>
    public static Action<XaItem, SpoSavingContext>? Saving
    {
        get => SavingHook.Value;
        set => SavingHook.Value = value;
    }
}

[SpoEntity("6c3f9a20-2b4d-4e7f-8a1c-5d6e7f80a101")]
public partial class XaItem : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoSequential(SeriesBy = new[] { nameof(Region) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(3)] public string Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); } = "";
    [SpoField(4)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
    [SpoField(5)] public string Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); } = "";
    [SpoField(6)] public string Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); } = "";
    [SpoField(7)] public string Echo { get => field; set => SetPropertyValue(nameof(Echo), ref field, value); } = "";
    [SpoField(8)] public string? Private { get => GetPropertyValue(nameof(Private), ref field); set => SetPropertyValue(nameof(Private), ref field, value); }

    // Both sides: what the client's own OnChanged set, it sends; the server's run sets the same value again.
    protected override void OnChanged(string propertyName, object? oldValue, object? newValue)
    {
        if (propertyName == nameof(Name))
            Echo = Name + "!";
    }

    [SpoHook(SpoHookSide.Server)]
    protected override void OnSaving(SpoSavingContext save) => XaScript.Saving?.Invoke(this, save);

    protected override void OnSavingServer(SpoSavingContext save) => XaScript.Server?.Invoke(this, save);
}

[SpoEntity("6c3f9a20-2b4d-4e7f-8a1c-5d6e7f80a102")]
public partial class XaLog : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
}

[SpoEntity("6c3f9a20-2b4d-4e7f-8a1c-5d6e7f80a103")]
public partial class XaPost : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoAssociation("XaPost-Tags")] public partial SpoCollection<XaTag> Tags { get; }
}

[SpoEntity("6c3f9a20-2b4d-4e7f-8a1c-5d6e7f80a104")]
public partial class XaTag : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("XaPost-Tags")] public partial SpoCollection<XaPost> Posts { get; }
}

[SpoEntity("6c3f9a20-2b4d-4e7f-8a1c-5d6e7f80a105")]
public partial class XaPlain : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoDatabaseKey]
[SpoEntity("6c3f9a20-2b4d-4e7f-8a1c-5d6e7f80a106")]
public partial class XaKeyOrder : SPOLiteObject<int>
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(20), SpoDatabaseValue(SpoDatabaseValueOn.Insert)] public string? Mark => GetPropertyValue(nameof(Mark), ref mark);
    private string? mark;
    [SpoAssociation("XaKeyOrder-Lines")] public partial SpoCollection<XaKeyLine> Lines { get; }
}

/// <summary>A line whose server-only hook changes the order it is given: an object of the same change set.</summary>
[SpoDatabaseKey]
[SpoEntity("6c3f9a20-2b4d-4e7f-8a1c-5d6e7f80a107")]
public partial class XaKeyLine : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("XaKeyOrder-Lines")] public partial XaKeyOrder? Order { get; set; }

    [SpoHook(SpoHookSide.Server)]
    protected override void OnChanged(string propertyName, object? oldValue, object? newValue)
    {
        if (propertyName == nameof(Order) && Order is { } order)
            order.Code = "server";
    }
}

public sealed class XaKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [XaKeyOrder.SpoMetadata, XaKeyLine.SpoMetadata];
}

public sealed class XaModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [XaItem.SpoMetadata, XaLog.SpoMetadata, XaPost.SpoMetadata, XaTag.SpoMetadata, XaPlain.SpoMetadata];
}

/// <summary>The server half of a remote commit (card P1.F26.6) on real SQLite: a change set applied under the caller's context and answered per entry.</summary>
public sealed class ServerApplyTests : IDisposable
{
    // Items named "hidden…" are not readable for the caller.
    private sealed class HideHidden : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == XaItem.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<XaItem>(x => !x.Name.StartsWith("hidden", StringComparison.Ordinal))
                : null;
    }

    // Secret may not be written, Private may not be read.
    private sealed class Grants : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == XaItem.SpoMetadata.ClrName
            && ((field.ClrName == nameof(XaItem.Secret) && operation != SpoOperation.Read) || (field.ClrName == nameof(XaItem.Private) && operation == SpoOperation.Read))
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    private readonly SqliteDatabase db = new();
    private readonly SpoModel guarded;
    private readonly SpoModel plain;

    public ServerApplyTests()
    {
        XaScript.Server = null;
        XaScript.Saving = null;
        guarded = new SpoModelBuilder().AddModule<XaModule>().UseQueryFilter(new HideHidden()).UseFieldAccess(new Grants()).Build(new SqliteProvider());
        plain = new SpoModelBuilder().AddModule<XaModule>().Build(new SqliteProvider());
    }

    public void Dispose() => db.Dispose();

    private SpoObjectSpace Server(SpoModel? model = null)
    {
        var space = (SpoObjectSpace)(model ?? guarded).OpenObjectSpace(db.ConnectionString);
        space.RunningSide = SpoHookSide.Server;
        return space;
    }

    private ISpoObjectSpace Plain() => plain.OpenObjectSpace(db.ConnectionString);

    private static Guid Id(EntityMetadata metadata) => metadata.Id.Value;

    private static int Num(EntityMetadata metadata, string name) => metadata.Properties.First(p => p.ClrName == name).Number;

    private static SpoWireField F(string name, object? value) => new(Num(XaItem.SpoMetadata, name), SpoWireValue.From(value));

    private static SpoChangeSet Set(params SpoRemoteChange[] entries) => new() { RequestId = Guid.CreateVersion7(), Entries = entries };

    private static SpoChangeInsert Insert(Guid key, params SpoWireField[] fields) =>
        new() { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(key), Fields = fields };

    private static SpoChangeUpdate Update(Guid key, long version, params SpoWireField[] fields) =>
        new() { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(key), Version = version, Fields = fields };

    // Both messages travel as JSON, as they do between client and server: the answer must be wire-ready.
    private static async Task<SpoRemoteCommitAnswer> Apply(SpoObjectSpace server, SpoChangeSet set, Func<ServerAccepted, CancellationToken, ValueTask>? preCommit = null,
        bool async = true)
    {
        var sent = SpoWireJson.Read(SpoWireJson.Write(set, SpoWireJsonContext.Default.SpoChangeSet), SpoWireJsonContext.Default.SpoChangeSet);
        var answer = async
            ? await server.ApplyChangeSetAsync(true, sent, preCommit, default)
            : server.ApplyChangeSetAsync(false, sent, preCommit, default).AsTask().GetAwaiter().GetResult();
        return SpoWireJson.Read(SpoWireJson.Write(answer, SpoWireJsonContext.Default.SpoRemoteCommitAnswer), SpoWireJsonContext.Default.SpoRemoteCommitAnswer);
    }

    [Theory]
    [InlineData(0)] // the referring row has the wrong type
    [InlineData(2)] // no such entry
    public async Task AnInvalidPendingReferenceIsRejectedBeforeRowsAreStaged(int index)
    {
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder().AddModule<DkReferenceModule>().UseTrace(trace).Build(new SqliteProvider());
        using var server = Server(model);
        trace.Clear();
        var line = new SpoChangeInsert
        {
            Entity = Id(DkLine.SpoMetadata), Key = SpoWireValue.Null,
            Fields = [new SpoWireField(Num(DkLine.SpoMetadata, nameof(DkLine.Order)), SpoWireValue.FromPendingKey(index))],
        };
        var order = new SpoChangeInsert { Entity = Id(DkOrder.SpoMetadata), Key = SpoWireValue.Null, Fields = [] };

        await Assert.ThrowsAsync<SpoWireException>(() => Apply(server, Set(line, order)));

        Assert.Empty(trace.Entries);
        Assert.Empty(server.ModifiedObjects);
    }

    private static int[] Numbers(SpoRemoteRow row) => [.. row.Fields.Select(f => f.Number).Order()];

    private static object? Value(SpoRemoteRow row, EntityMetadata metadata, string name)
    {
        var property = metadata.Properties.First(p => p.ClrName == name);
        return row.Fields.Single(f => f.Number == property.Number).Value.ToClr(property);
    }

    // A saved item through the plain model, with the version it has now.
    private XaItem Seed(string name, string region = "R", bool deleted = false)
    {
        using var space = Plain();
        var item = space.CreateObject<XaItem>();
        item.Name = name;
        item.Region = region;
        item.Note = "note";
        space.CommitChanges();
        if (deleted)
        {
            space.Delete(item);
            space.CommitChanges();
        }
        return item;
    }

    private XaItem? Read(Guid key)
    {
        using var space = Plain();
        return space.Query<XaItem>().IncludeDeleted().FirstOrDefault(x => x.Id == key);
    }

    private int CountItems()
    {
        using var space = Plain();
        return space.Query<XaItem>().IncludeDeleted().Count();
    }

    [Fact]
    public async Task AnInsertKeepsTheClientsKeyAndAnswersOnlyTheValuesTheServerSet()
    {
        XaScript.Server = (item, _) => (item.Stamp, item.Private) = ("server", "private");
        var key = Guid.CreateVersion7();
        using var server = Server();

        // The client's own OnChanged already set Echo: the server's run sets the same value, so Echo is not a server change.
        // Secret, which the caller may not write, is not sent: the client's code never set it (card P1.F26.20).
        var answer = await Apply(server, Set(Insert(key, F("Name", "a"), F("Region", "R"), F("Note", "n"), F("Echo", "a!"), F("Private", null))));

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(0, entry.Index);
        Assert.Equal(SpoRemoteEntryStatus.Saved, entry.Status);
        var row = entry.Row!;
        Assert.Equal(key, row.Key.ToClr(SpoWireType.Of(typeof(Guid))));
        Assert.Equal(1, row.Version);
        var numbers = Numbers(row);
        Assert.Contains(Num(XaItem.SpoMetadata, "Number"), numbers);
        Assert.Contains(Num(XaItem.SpoMetadata, "Stamp"), numbers);
        Assert.Contains(BaseFieldNumbers.CreatedAt, numbers);
        Assert.Contains(BaseFieldNumbers.ModifiedAt, numbers);
        foreach (var client in new[] { "Name", "Region", "Note", "Echo", "Secret" })
            Assert.DoesNotContain(Num(XaItem.SpoMetadata, client), numbers);
        // Set by the server, but the caller may not read it.
        Assert.DoesNotContain(Num(XaItem.SpoMetadata, "Private"), numbers);
        Assert.DoesNotContain(BaseFieldNumbers.Version, numbers);
        Assert.DoesNotContain(BaseFieldNumbers.Id, numbers);
        Assert.Equal(1L, Value(row, XaItem.SpoMetadata, "Number"));
        Assert.Equal("server", Value(row, XaItem.SpoMetadata, "Stamp"));
        Assert.Null(answer.Created);

        var stored = Read(key)!;
        Assert.Equal(("a", "R", "n", "a!", "server", 1L, "private"), (stored.Name, stored.Region, stored.Note, stored.Echo, stored.Stamp, stored.Number, stored.Private));
    }

    [Fact]
    public async Task AnUpdateAnswersWhatOnChangedAndTheServerHookSetButNotTheClientsValues()
    {
        var seeded = Seed("old");
        XaScript.Server = (item, _) => item.Note = "by server";
        using var server = Server();

        // Echo is not sent: the server's OnChanged sets it, so it is a server value. Note is sent, then changed by the server hook.
        var answer = await Apply(server, Set(Update(seeded.Id, seeded.Version, F("Name", "new"), F("Note", "by client"))), async: false);

        var row = Assert.Single(answer.Entries).Row!;
        Assert.Equal(seeded.Version + 1, row.Version);
        var numbers = Numbers(row);
        Assert.Contains(Num(XaItem.SpoMetadata, "Echo"), numbers);
        Assert.Contains(Num(XaItem.SpoMetadata, "Note"), numbers);
        Assert.Contains(BaseFieldNumbers.ModifiedAt, numbers);
        Assert.DoesNotContain(Num(XaItem.SpoMetadata, "Name"), numbers);
        Assert.DoesNotContain(BaseFieldNumbers.CreatedAt, numbers);
        Assert.Equal("new!", Value(row, XaItem.SpoMetadata, "Echo"));
        Assert.Equal("by server", Value(row, XaItem.SpoMetadata, "Note"));
        var stored = Read(seeded.Id)!;
        Assert.Equal(("new", "new!", "by server", seeded.Version + 1), (stored.Name, stored.Echo, stored.Note, stored.Version));
    }

    [Fact]
    public async Task AnUpdateWithTheClientsEchoReportsNoClientValue()
    {
        var seeded = Seed("old");
        using var server = Server();

        var answer = await Apply(server, Set(Update(seeded.Id, seeded.Version, F("Name", "new"), F("Echo", "new!"))));

        var numbers = Numbers(Assert.Single(answer.Entries).Row!);
        Assert.DoesNotContain(Num(XaItem.SpoMetadata, "Echo"), numbers);
        Assert.DoesNotContain(Num(XaItem.SpoMetadata, "Name"), numbers);
        Assert.Equal([BaseFieldNumbers.ModifiedAt], numbers);
    }

    [Fact]
    public async Task AnUpdateWithNoFieldsIsUnchangedAndRunsNoCallback()
    {
        var seeded = Seed("same");
        var called = false;
        using var server = Server();

        var answer = await Apply(server, Set(Update(seeded.Id, seeded.Version)), (_, _) =>
        {
            called = true;
            return ValueTask.CompletedTask;
        });

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(SpoRemoteEntryStatus.Unchanged, entry.Status);
        Assert.Null(entry.Row);
        Assert.False(called);
        Assert.Equal(seeded.Version, Read(seeded.Id)!.Version);
    }

    [Fact]
    public async Task AFieldSentWithTheStoredValueIsWritten()
    {
        // Card P1.F26.28: the client sends a field whose bit it holds, a value set back included, and locally that value is written (D-106).
        var seeded = Seed("same");
        using var server = Server();

        var answer = await Apply(server, Set(Update(seeded.Id, seeded.Version, F("Note", "note"))));

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(SpoRemoteEntryStatus.Saved, entry.Status);
        Assert.Equal(seeded.Version + 1, entry.Row!.Version);
        Assert.Equal(seeded.Version + 1, Read(seeded.Id)!.Version);
        Assert.Equal("note", Read(seeded.Id)!.Note);
    }

    [Fact]
    public async Task ASoftDeleteWritesTheFieldsItCarriesWithTheMarkUnderTheFieldRules()
    {
        // Card P1.F26.28: as a local soft delete of a changed object writes the change with the flag.
        var seeded = Seed("deleted with a note");
        SpoChangeDelete Delete(Guid key, long? version, params SpoWireField[] fields) =>
            new() { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(key), Version = version, Fields = fields };

        using (var server = Server())
        {
            var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => Apply(server, Set(Delete(seeded.Id, seeded.Version, F("Note", "x"), F("Secret", "s")))));
            Assert.Equal((SpoWriteOperation.Delete, SpoAccessDeniedException.FieldNotGranted), (denied.Operation, denied.ReasonCode));
        }
        Assert.Equal(("note", false), (Read(seeded.Id)!.Note, Read(seeded.Id)!.SystemIsDeleted));

        using (var server = Server())
            Assert.Equal(SpoRemoteEntryStatus.Saved, Assert.Single((await Apply(server, Set(Delete(seeded.Id, seeded.Version, F("Note", "gone"))))).Entries).Status);
        Assert.Equal(("gone", true, seeded.Version + 1), (Read(seeded.Id)!.Note, Read(seeded.Id)!.SystemIsDeleted, Read(seeded.Id)!.Version));

        // A hard delete keeps no row the fields could go to.
        Guid plainKey;
        using (var space = Plain())
        {
            var row = space.CreateObject<XaPlain>();
            row.Name = "plain";
            space.CommitChanges();
            plainKey = row.Id;
        }
        using (var server = Server())
            await Assert.ThrowsAsync<SpoWireException>(() => Apply(server, Set(new SpoChangeDelete
            {
                Entity = Id(XaPlain.SpoMetadata), Key = SpoWireValue.From(plainKey), Fields = [new(1, SpoWireValue.From("x"))],
            })));
    }

    [Fact]
    public async Task ARowThatLeavesTheCallersReadFilterIsSavedHidden()
    {
        var seeded = Seed("visible");
        using var server = Server();

        var answer = await Apply(server, Set(Update(seeded.Id, seeded.Version, F("Name", "hidden now"))));

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(SpoRemoteEntryStatus.SavedHidden, entry.Status);
        Assert.Null(entry.Row);
        Assert.Equal("hidden now", Read(seeded.Id)!.Name);
    }

    [Fact]
    public async Task AWrongVersionIsAConflictAndWritesNothing()
    {
        var seeded = Seed("v");
        using var server = Server();

        await Assert.ThrowsAsync<SpoConcurrencyException>(() => Apply(server, Set(Update(seeded.Id, seeded.Version + 1, F("Name", "x")))));

        Assert.Equal(("v", seeded.Version), (Read(seeded.Id)!.Name, Read(seeded.Id)!.Version));
    }

    [Fact]
    public async Task AHiddenOrMissingRowIsTheConflictALostRowGives()
    {
        var hidden = Seed("hidden row");
        var deleted = Seed("deleted row", deleted: true);
        using var server = Server();

        await Assert.ThrowsAsync<SpoConcurrencyException>(() => Apply(server, Set(Update(hidden.Id, hidden.Version, F("Note", "x")))));
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => Apply(server, Set(Update(Guid.CreateVersion7(), 1, F("Note", "x")))));
        // A soft-deleted row is not there for an update or a delete; only a restore reads it.
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => Apply(server, Set(Update(deleted.Id, deleted.Version, F("Note", "x")))));
        await Assert.ThrowsAsync<SpoConcurrencyException>(() => Apply(server, Set(new SpoChangeDelete { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(hidden.Id), Version = hidden.Version })));
        Assert.Equal("note", Read(hidden.Id)!.Note);
    }

    [Fact]
    public async Task WithoutVersioningAMissingRowIsTheRowMissingError()
    {
        using var server = Server();

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => Apply(server, Set(new SpoChangeUpdate
        {
            Entity = Id(XaPlain.SpoMetadata), Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new(Num(XaPlain.SpoMetadata, "Name"), SpoWireValue.From("x"))],
        })));

        Assert.Equal(SpoObjectSpaceException.RowMissing, error.Code);
    }

    public static TheoryData<int> ServerSetNumbers() =>
    [
        BaseFieldNumbers.Id, BaseFieldNumbers.CreatedAt, BaseFieldNumbers.ModifiedAt, BaseFieldNumbers.IsDeleted, BaseFieldNumbers.DeletedAt,
        BaseFieldNumbers.Version, BaseFieldNumbers.CreatedBy, BaseFieldNumbers.TenantId, BaseFieldNumbers.CompanyId, BaseFieldNumbers.SpoType,
        2, // the sequential number
    ];

    [Theory]
    [MemberData(nameof(ServerSetNumbers))]
    public async Task EachServerSetFieldIsRefusedWithItsNumberAndNothingIsWritten(int number)
    {
        var seeded = Seed("s");
        var before = CountItems();
        using var server = Server();
        // A value of the field's own type where there is one, so the refusal is not a malformed value.
        var column = XaItem.SpoMetadata.Properties.FirstOrDefault(p => p.Number == number);
        var value = column is null ? SpoWireValue.From(Guid.CreateVersion7()) : SpoWireValue.From(Default(column.ClrType));
        var bad = new SpoWireField(number, value);

        var onInsert = await Assert.ThrowsAsync<SpoFieldRefusedException>(() => Apply(server, Set(Insert(Guid.CreateVersion7(), F("Name", "n")), Insert(Guid.CreateVersion7(), F("Name", "m"), bad))));
        var onUpdate = await Assert.ThrowsAsync<SpoFieldRefusedException>(() => Apply(server, Set(Update(seeded.Id, seeded.Version, F("Note", "x"), bad))));

        Assert.Equal((1, number, Id(XaItem.SpoMetadata), SpoFieldRefusedException.ErrorCode), (onInsert.Index, onInsert.Field, onInsert.Entity, onInsert.Code));
        Assert.Equal((0, number), (onUpdate.Index, onUpdate.Field));
        Assert.Equal(before, CountItems());
        Assert.Equal(("note", seeded.Version), (Read(seeded.Id)!.Note, Read(seeded.Id)!.Version));
    }

    private static object? Default(Type type) =>
        type == typeof(string) ? "x" : type == typeof(long) ? 5L : type == typeof(bool) ? true : type == typeof(DateTime) ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        : type == typeof(Guid) ? Guid.CreateVersion7() : null;

    [Fact]
    public async Task AFieldTheCallerMayNotWriteIsDeniedOnUpdateAndOnAnInsertThatChangesIt()
    {
        // Card P1.F26.28: the local write gate's denial (SpoAccessDeniedException, spo.field-not-granted), not SPO1218.
        var seeded = Seed("w");
        // One ObjectSpace for each, as the server makes one for each request: the refused commit keeps its changes.
        using var first = Server();
        using var second = Server();

        var onUpdate = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => Apply(first, Set(Update(seeded.Id, seeded.Version, F("Secret", "s")))));
        var onInsert = await Assert.ThrowsAsync<SpoAccessDeniedException>(() => Apply(second, Set(Insert(Guid.CreateVersion7(), F("Name", "n"), F("Secret", "s")))));

        Assert.Equal((SpoWriteOperation.Update, SpoAccessDeniedException.FieldNotGranted), (onUpdate.Operation, onUpdate.ReasonCode));
        Assert.Equal((SpoWriteOperation.Insert, SpoAccessDeniedException.FieldNotGranted), (onInsert.Operation, onInsert.ReasonCode));
        Assert.Equal(seeded.Version, Read(seeded.Id)!.Version);
        Assert.Equal(1, CountItems());
    }

    [Fact]
    public async Task AFieldDenialLeavesChangesFromServerHooksUncommitted()
    {
        var seeded = Seed("restricted");
        var newLog = Guid.Empty;
        var ranServerHook = false;
        XaScript.Saving = (_, save) =>
        {
            var log = save.Space.CreateObject<XaLog>();
            log.Text = "staged by OnSaving";
            newLog = log.Id;
        };
        XaScript.Server = (item, _) =>
        {
            ranServerHook = true;
            item.Note = "staged by OnSavingServer";
        };
        using var server = Server();

        var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(() =>
            Apply(server, Set(Update(seeded.Id, seeded.Version, F("Secret", "changed")))));

        Assert.Equal(SpoAccessDeniedException.FieldNotGranted, denied.ReasonCode);
        Assert.NotEqual(Guid.Empty, newLog);
        Assert.True(ranServerHook);
        var stored = Read(seeded.Id)!;
        Assert.Equal(("note", seeded.Version), (stored.Note, stored.Version));
        using var check = Plain();
        Assert.Null(check.GetObjectByKey<XaLog>(SpoKeyValue.FromGuid(newLog)));
    }

    [Fact]
    public async Task AnInsertCarryingAFieldTheCallerMayNotWriteIsDeniedTheSameForARightAndAWrongGuess()
    {
        // Card P1.F26.20: the new object's value ("") and any other value answer alike, so the answer tells nothing about the value.
        var refusals = new List<SpoAccessDeniedException>();
        foreach (var guess in new[] { "", "s", "' OR 1=1 --" })
        {
            using var server = Server();
            refusals.Add(await Assert.ThrowsAsync<SpoAccessDeniedException>(() => Apply(server, Set(Insert(Guid.CreateVersion7(), F("Name", "n"), F("Secret", guess))))));
        }

        Assert.All(refusals, r => Assert.Equal((SpoWriteOperation.Insert, SpoAccessDeniedException.FieldNotGranted, refusals[0].Message), (r.Operation, r.ReasonCode, r.Message)));
        Assert.Equal(0, CountItems());

        // An insert that does not carry it saves, with the value the new object has on the server.
        var key = Guid.CreateVersion7();
        using (var server = Server())
            Assert.Equal(SpoRemoteEntryStatus.Saved, Assert.Single((await Apply(server, Set(Insert(key, F("Name", "n"))))).Entries).Status);
        Assert.Equal("", Read(key)!.Secret);
    }

    [Fact]
    public async Task ASeriesFieldIsFrozenOnceTheRowHasItsNumber()
    {
        var seeded = Seed("numbered", region: "A");
        using var server = Server();

        var error = await Assert.ThrowsAsync<SpoFieldRefusedException>(() => Apply(server, Set(Update(seeded.Id, seeded.Version, F("Region", "B")))));

        Assert.Equal(Num(XaItem.SpoMetadata, "Region"), error.Field);
        Assert.Equal("A", Read(seeded.Id)!.Region);
    }

    [Fact]
    public async Task MalformedEntriesAreRefusedBeforeAnythingIsRead()
    {
        var seeded = Seed("m");
        using var server = Server();

        // An unknown entity, an unknown field, a duplicate field, a missing version, an empty key, a duplicate row, a restore of a class without soft delete.
        SpoChangeSet[] sets =
        [
            Set(new SpoChangeDelete { Entity = Guid.CreateVersion7(), Key = SpoWireValue.From(seeded.Id), Version = 1 }),
            Set(Update(seeded.Id, seeded.Version, new SpoWireField(999, SpoWireValue.From("x")))),
            Set(Update(seeded.Id, seeded.Version, F("Note", "a"), F("Note", "b"))),
            Set(new SpoChangeUpdate { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(seeded.Id), Fields = [F("Note", "a")] }),
            Set(Insert(Guid.Empty, F("Name", "n"))),
            Set(Update(seeded.Id, seeded.Version, F("Note", "a")), new SpoChangeDelete { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(seeded.Id), Version = seeded.Version }),
            Set(new SpoChangeRestore { Entity = Id(XaPlain.SpoMetadata), Key = SpoWireValue.From(seeded.Id) }),
            Set(new SpoChangeLink { Entity = Id(XaPost.SpoMetadata), Key = SpoWireValue.From(seeded.Id), Association = "nope", Target = SpoWireValue.From(seeded.Id) }),
        ];
        foreach (var set in sets)
            await Assert.ThrowsAsync<SpoWireException>(() => Apply(server, set));
        Assert.Equal(("note", seeded.Version), (Read(seeded.Id)!.Note, Read(seeded.Id)!.Version));
    }

    [Fact]
    public async Task ADeleteSoftDeletesAndAnswersTheNewVersion()
    {
        var seeded = Seed("gone");
        using var server = Server();

        var answer = await Apply(server, Set(new SpoChangeDelete { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(seeded.Id), Version = seeded.Version }));

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(SpoRemoteEntryStatus.Saved, entry.Status);
        Assert.Equal(seeded.Version + 1, entry.Row!.Version);
        Assert.Contains(BaseFieldNumbers.IsDeleted, Numbers(entry.Row));
        Assert.True(Read(seeded.Id)!.IsDeleted);
    }

    [Fact]
    public async Task ARestoreBringsASoftDeletedRowBackAndALiveRowIsRefused()
    {
        var deleted = Seed("back", deleted: true);
        var live = Seed("live");
        using var server = Server();
        var version = Read(deleted.Id)!.Version;

        var answer = await Apply(server, Set(new SpoChangeRestore { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(deleted.Id), Version = version }));
        using var again = Server();
        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            Apply(again, Set(new SpoChangeRestore { Entity = Id(XaItem.SpoMetadata), Key = SpoWireValue.From(live.Id), Version = live.Version })));

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(SpoRemoteEntryStatus.Saved, entry.Status);
        Assert.Equal(version + 1, entry.Row!.Version);
        Assert.False(Read(deleted.Id)!.IsDeleted);
        Assert.Equal(SpoObjectSpaceException.NotDeleted, error.Code);
    }

    [Fact]
    public async Task LinksAreAddedAndRemovedThroughTheCollectionsAndARepeatIsAUniqueViolation()
    {
        Guid post, tag;
        using (var space = Plain())
        {
            var p = space.CreateObject<XaPost>();
            var t = space.CreateObject<XaTag>();
            (p.Title, t.Name) = ("p", "t");
            space.CommitChanges();
            (post, tag) = (p.Id, t.Id);
        }
        var newPost = Guid.CreateVersion7();
        var newTag = Guid.CreateVersion7();
        SpoChangeLink Link(Guid owner, Guid target) =>
            new() { Entity = Id(XaPost.SpoMetadata), Key = SpoWireValue.From(owner), Association = "XaPost-Tags", Target = SpoWireValue.From(target) };

        using (var server = Server())
        {
            var answer = await Apply(server, Set(
                Link(post, tag),
                new SpoChangeInsert { Entity = Id(XaPost.SpoMetadata), Key = SpoWireValue.From(newPost), Fields = [new(1, SpoWireValue.From("np"))] },
                new SpoChangeInsert { Entity = Id(XaTag.SpoMetadata), Key = SpoWireValue.From(newTag), Fields = [new(1, SpoWireValue.From("nt"))] },
                Link(newPost, newTag),
                Link(newPost, tag)));
            Assert.Equal([SpoRemoteEntryStatus.Saved, SpoRemoteEntryStatus.Saved, SpoRemoteEntryStatus.Saved, SpoRemoteEntryStatus.Saved, SpoRemoteEntryStatus.Saved],
                answer.Entries.Select(e => e.Status));
            Assert.All(answer.Entries.Where(e => e.Index is 0 or 3 or 4), e => Assert.Null(e.Row));
        }
        // Card P1.F26.28: a link already stored is written again and fails as locally.
        using (var server = Server())
            await Assert.ThrowsAsync<SpoUniqueViolationException>(() => Apply(server, Set(Link(post, tag))));
        using (var server = Server())
        {
            var unlink = new SpoChangeUnlink { Entity = Id(XaPost.SpoMetadata), Key = SpoWireValue.From(post), Association = "XaPost-Tags", Target = SpoWireValue.From(tag) };
            Assert.Equal(SpoRemoteEntryStatus.Saved, Assert.Single((await Apply(server, Set(unlink))).Entries).Status);
        }

        using var check = Plain();
        Assert.Empty(check.GetObjectByKey<XaPost>(SpoKeyValue.FromGuid(post))!.Tags);
        Assert.Equal(new[] { newTag, tag }.Order(), check.GetObjectByKey<XaPost>(SpoKeyValue.FromGuid(newPost))!.Tags.Select(t => t.Id).Order());
    }

    [Fact]
    public async Task ARowAServerOnSavingCreatesIsReportedAsCreatedWithEveryField()
    {
        XaScript.Saving = (item, save) =>
        {
            if (item.Name != "log" || !save.IsNew)
                return;
            var log = save.Space.CreateObject<XaLog>();
            (log.Text, log.Count) = ("made by the server", 3);
        };
        using var server = Server();

        var answer = await Apply(server, Set(Insert(Guid.CreateVersion7(), F("Name", "log"), F("Region", "R"))));

        var created = Assert.Single(answer.Created!);
        Assert.Equal(Id(XaLog.SpoMetadata), created.Entity);
        Assert.Equal(1, created.Version);
        Assert.Null(created.Company);
        // The Guid actor ids are columns only with built-in security (card P1.F14.2); this model has none.
        var expected = XaLog.SpoMetadata.Properties.Where(p => p.Number is not (BaseFieldNumbers.Id or BaseFieldNumbers.Version or BaseFieldNumbers.CreatedById or BaseFieldNumbers.ModifiedById or BaseFieldNumbers.DeletedById)).Select(p => p.Number).Order().ToArray();
        Assert.Equal(expected, Numbers(created));
        Assert.Equal("made by the server", Value(created, XaLog.SpoMetadata, "Text"));
        Assert.Equal(3, Value(created, XaLog.SpoMetadata, "Count"));
        using var check = Plain();
        Assert.Equal("made by the server", check.GetObjectByKey<XaLog>(SpoKeyValue.FromGuid((Guid)created.Key.ToClr(SpoWireType.Of(typeof(Guid)))!))!.Text);
    }

    [Fact]
    public async Task ThePreCommitCallbackSeesTheAcceptedEntriesInsideTheTransaction()
    {
        var seeded = Seed("pc");
        XaScript.Saving = (item, save) =>
        {
            if (save.IsNew)
                save.Space.CreateObject<XaLog>().Text = "audit";
        };
        var key = Guid.CreateVersion7();
        ServerAccepted? seen = null;
        using (var failing = Server())
            // The third entry is a lost row: the set fails before the commit, and the callback is not reached.
            await Assert.ThrowsAsync<SpoConcurrencyException>(() => Apply(failing, Set(Insert(key, F("Name", "n")), Update(seeded.Id, seeded.Version, F("Note", "note")),
                Update(Guid.CreateVersion7(), 1)), (accepted, _) =>
            {
                seen = accepted;
                return ValueTask.CompletedTask;
            }));
        Assert.Null(seen);
        using var server = Server();

        await Apply(server, Set(Insert(key, F("Name", "n")), Update(seeded.Id, seeded.Version)), (accepted, _) =>
        {
            seen = accepted;
            return ValueTask.CompletedTask;
        });

        Assert.NotNull(seen);
        Assert.NotNull(seen.Transaction);
        Assert.NotNull(seen.Connection);
        Assert.Equal(3, seen.Entries.Count);
        Assert.Equal(new ServerAcceptedEntry(0, Id(XaItem.SpoMetadata), SpoKeyValue.FromGuid(key), ServerAcceptedOperation.Insert, true), seen.Entries[0]);
        Assert.Equal(new ServerAcceptedEntry(1, Id(XaItem.SpoMetadata), SpoKeyValue.FromGuid(seeded.Id), ServerAcceptedOperation.Update, false), seen.Entries[1]);
        Assert.Equal((-1, Id(XaLog.SpoMetadata), ServerAcceptedOperation.Created), (seen.Entries[2].Index, seen.Entries[2].Entity, seen.Entries[2].Operation));
    }

    [Fact]
    public async Task AThrowingCallbackRollsTheWholeCommitBack()
    {
        var seeded = Seed("rb");
        var key = Guid.CreateVersion7();
        using var server = Server();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Apply(server, Set(Insert(key, F("Name", "n"), F("Region", "R")), Update(seeded.Id, seeded.Version, F("Note", "changed"))),
            (_, _) => throw new InvalidOperationException("marker refused")));

        Assert.Null(Read(key));
        Assert.Equal(("note", seeded.Version), (Read(seeded.Id)!.Note, Read(seeded.Id)!.Version));
        // The counter went back with the transaction: the next row of the series gets the number the failed one had.
        using var next = Server();
        var answer = await Apply(next, Set(Insert(Guid.CreateVersion7(), F("Name", "n2"), F("Region", "R"))));
        Assert.Equal(2L, Value(answer.Entries[0].Row!, XaItem.SpoMetadata, "Number"));
    }

    [Fact]
    public async Task ACompanyOnAnInsertOfAClassThatIsNotCompanyOwnedIsRefused()
    {
        using var server = Server();

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => Apply(server, Set(Insert(Guid.CreateVersion7(), F("Name", "n")) with { Company = Guid.CreateVersion7() })));

        Assert.Equal(SpoObjectSpaceException.NotCompanyOwned, error.Code);
        Assert.Equal(0, CountItems());
    }

    [Fact]
    public async Task AMissingLinkEndIsTheRowMissingError()
    {
        using var server = Server();

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => Apply(server, Set(new SpoChangeLink
        {
            Entity = Id(XaPost.SpoMetadata), Key = SpoWireValue.From(Guid.CreateVersion7()), Association = "XaPost-Tags", Target = SpoWireValue.From(Guid.CreateVersion7()),
        })));

        Assert.Equal(SpoObjectSpaceException.RowMissing, error.Code);
    }

    // The fix behind the apply's saved-hidden check, seen locally: a write filter evaluated in memory on an object loaded with a withheld field.
    private sealed class FilterReadAndUpdate : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation is SpoOperation.Read or SpoOperation.Update && type.ClrName == XaItem.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<XaItem>(x => !x.Name.StartsWith("hidden", StringComparison.Ordinal))
                : null;
    }

    [Fact]
    public void ALocalUpdateOfAnObjectWithAWithheldFieldPassesTheInMemoryWriteFilter()
    {
        var seeded = Seed("local");
        var model = new SpoModelBuilder().AddModule<XaModule>().UseQueryFilter(new FilterReadAndUpdate()).UseFieldAccess(new Grants()).Build(new SqliteProvider());
        using var space = model.OpenObjectSpace(db.ConnectionString);
        var item = space.GetObjectByKey<XaItem>(SpoKeyValue.FromGuid(seeded.Id))!;

        item.Note = "changed";
        space.CommitChanges();

        Assert.Equal("changed", Read(seeded.Id)!.Note);
    }

    [Fact]
    public async Task OnlyAServerObjectSpaceAppliesAChangeSet()
    {
        using var local = (SpoObjectSpace)guarded.OpenObjectSpace(db.ConnectionString);

        await Assert.ThrowsAsync<InvalidOperationException>(() => local.ApplyChangeSetAsync(true, Set(), null, default).AsTask());
    }

    // ---- End to end: a remote client ObjectSpace whose seam hands its change set to a server ObjectSpace over JSON ----

    private sealed class ApplyingRemote(Func<SpoObjectSpace> server, Action<SpoRemoteCommitAnswer>? seen = null) : ISpoRemoteOperations
    {
        public ValueTask<SpoRemoteUploadAnswer> UploadAsync(bool async, SpoRemoteUploadRequest request, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<Stream> OpenFileAsync(bool async, SpoRemoteFileRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<SpoRemoteSession> OpenAsync(bool async, SpoRemoteSessionRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new SpoRemoteSession
            {
                UserId = "user-1",
                Roles = ["clerk"],
                AllowedCompanyIds = [],
                CompanyIds = [],
                Limits = new SpoRemoteLimits
                {
                    MaxBodyBytes = 1 << 20, MaxChangeSetEntries = 100, MaxFilterDepth = 8, MaxFilterNodes = 100, MaxInItems = 100, MaxChangeSetFields = 512, MaxFilterLiteralLength = 1024,
                    MaxPageSize = 1000, MaxIncludeDepth = 3, TimeoutSeconds = 30,
                },
            });

        public ValueTask<SpoRemoteRows> ReadAsync(bool async, SpoRemoteRead request, CancellationToken cancellationToken) => throw new InvalidOperationException("read");

        public ValueTask<object?> ScalarAsync(bool async, SpoRemoteQuery query, CancellationToken cancellationToken) => throw new InvalidOperationException("scalar");

        public async ValueTask<SpoRemoteCommitAnswer> CommitAsync(bool async, SpoChangeSet changes, CancellationToken cancellationToken)
        {
            using var space = server();
            var answer = await Apply(space, changes, async: async);
            seen?.Invoke(answer);
            return answer;
        }

        public ValueTask<SpoRemoteOutcome> OutcomeAsync(bool async, Guid requestId, CancellationToken cancellationToken) => throw new InvalidOperationException("outcome");
    }

    [Fact]
    public async Task ARemoteClientGetsTheServerValuesOfItsCommitAndCommitsAgainWithTheNewVersion()
    {
        XaScript.Server = (item, _) => item.Stamp = "stamped " + item.Name;
        var clientModel = new SpoModelBuilder().AddModule<XaModule>().Define().BindRemote();
        await using var client = await SpoObjectSpace.OpenRemoteAsync(true, clientModel, new ApplyingRemote(() => Server(plain)), [], null, false, default);

        var item = client.CreateObject<XaItem>();
        item.Name = "first";
        item.Region = "R";
        await client.CommitChangesAsync();

        Assert.Equal(("first!", "stamped first", 1L, 1L), (item.Echo, item.Stamp, item.Number, item.Version));
        Assert.NotEqual(default, item.CreatedAt);
        Assert.False(client.IsModified);

        item.Name = "second";
        await client.CommitChangesAsync();

        Assert.Equal(("second!", "stamped second", 2L), (item.Echo, item.Stamp, item.Version));
        var stored = Read(item.Id)!;
        Assert.Equal(("second", "second!", "stamped second", 2L), (stored.Name, stored.Echo, stored.Stamp, stored.Version));
    }

    private sealed class DenyDatabaseEcho : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == DvNote.SpoMetadata.Id && field.ClrName == nameof(DvNote.Echo) && operation == SpoOperation.Read
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoteCommitReturnsTheFinalDatabaseValueOnlyWhenReadable(bool denied)
    {
        var builder = new SpoModelBuilder().AddModule<DvNoteModule>();
        if (denied)
            builder.UseFieldAccess(new DenyDatabaseEcho());
        var serverModel = builder.Build(new SqliteProvider());
        using (var setup = Server(serverModel))
            db.Execute("""
                CREATE TRIGGER "dv_note_echo" AFTER INSERT ON "DvNote" BEGIN
                    UPDATE "DvNote" SET "Echo" = 'from trigger' WHERE "Id" = new."Id";
                END
                """);
        var clientModel = new SpoModelBuilder().AddModule<DvNoteModule>().Define().BindRemote();
        SpoRemoteCommitAnswer? result = null;
        var remote = new ApplyingRemote(() => Server(serverModel), answer => result = answer);
        await using var client = await SpoObjectSpace.OpenRemoteAsync(true, clientModel, remote, [], null, false, default);
        var note = client.CreateObject<DvNote>();
        note.Number = 4;
        await client.CommitChangesAsync();

        var row = Assert.Single(result!.Entries).Row!;
        var number = Num(DvNote.SpoMetadata, nameof(DvNote.Echo));
        if (denied)
        {
            Assert.DoesNotContain(number, Numbers(row));
            Assert.Equal([number], row.Withheld);
            Assert.Throws<SpoFieldNotGrantedException>(() => _ = note.Echo);
        }
        else
        {
            Assert.Equal("from trigger", Value(row, DvNote.SpoMetadata, nameof(DvNote.Echo)));
            Assert.Equal("from trigger", note.Echo);
        }
        Assert.False(client.IsModified);
    }

    // ---- Card P1.F26.21: withheld fields in the answer and on the client ----

    [Fact]
    public async Task AReadDeniedFieldTheServerSetIsListedAsWithheldAndNeverSent()
    {
        XaScript.Server = (item, _) => item.Private = "server secret " + item.Name;
        using var server = Server();
        var privateField = Num(XaItem.SpoMetadata, "Private");

        var answer = await Apply(server, Set(Insert(Guid.CreateVersion7(), F("Name", "n"), F("Region", "R"))));

        var row = Assert.Single(answer.Entries).Row!;
        Assert.DoesNotContain(privateField, Numbers(row));
        Assert.Equal([privateField], row.Withheld);
        // A field the server did not set is neither sent nor listed.
        XaScript.Server = null;
        using var again = Server();
        var plainAnswer = await Apply(again, Set(Insert(Guid.CreateVersion7(), F("Name", "m"), F("Region", "R"))));
        Assert.Null(Assert.Single(plainAnswer.Entries).Row!.Withheld);
    }

    [Fact]
    public async Task ARemoteClientMarksAReadDeniedFieldAServerHookChangedAsNotGranted()
    {
        XaScript.Server = (item, _) => item.Private = "server secret";
        var clientModel = new SpoModelBuilder().AddModule<XaModule>().Define().BindRemote();
        await using var client = await SpoObjectSpace.OpenRemoteAsync(true, clientModel, new ApplyingRemote(() => Server()), [], null, false, default);

        var item = client.CreateObject<XaItem>();
        item.Name = "first";
        item.Region = "R";
        item.Private = "the client's";
        await client.CommitChangesAsync();

        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() => { _ = item.Private; });
        Assert.Equal("first", item.Name);
        Assert.False(client.IsModified);
        Assert.Equal("server secret", Read(item.Id)!.Private);
    }

    [Fact]
    public async Task ARowAServerHookCreatesComesBackAsAReadRowWithItsWithheldFieldNotGranted()
    {
        XaScript.Saving = (item, save) =>
        {
            if (item.Name != "spawn" || !save.IsNew)
                return;
            var made = save.Space.CreateObject<XaItem>();
            (made.Name, made.Region, made.Private) = ("made", "R", "hidden from the caller");
        };
        var clientModel = new SpoModelBuilder().AddModule<XaModule>().Define().BindRemote();
        Guid madeKey = default;
        var remote = new ApplyingRemote(() => Server(), answer => madeKey = (Guid)answer.Created![0].Key.ToClr(SpoWireType.Of(typeof(Guid)))!);
        await using var client = await SpoObjectSpace.OpenRemoteAsync(true, clientModel, remote, [], null, false, default);

        var item = client.CreateObject<XaItem>();
        item.Name = "spawn";
        item.Region = "R";
        await client.CommitChangesAsync();

        var made = (await client.GetObjectByKeyAsync<XaItem>(new SpoKeyValue(madeKey)))!;
        Assert.Equal(("made", 1L), (made.Name, made.Version));
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException>(() => { _ = made.Private; });
    }

    // ---- Card P1.F14.17: frozen series on delete fields & ReadableAsServerChange on soft-delete answers ----

    [Fact]
    public async Task ASoftDeleteChangingAFrozenSeriesFieldIsRefused()
    {
        var seeded = Seed("numbered", region: "A");
        using var server = Server();

        var error = await Assert.ThrowsAsync<SpoFieldRefusedException>(() => Apply(server, Set(new SpoChangeDelete
        {
            Entity = Id(XaItem.SpoMetadata),
            Key = SpoWireValue.From(seeded.Id),
            Version = seeded.Version,
            Fields = [F("Region", "B")],
        })));

        Assert.Equal(Num(XaItem.SpoMetadata, "Region"), error.Field);
        var stored = Read(seeded.Id)!;
        Assert.Equal("A", stored.Region);
        Assert.False(stored.IsDeleted);
    }

    [Fact]
    public async Task ASoftDeleteWhosePostHookRowLeavesTheCallersReadFilterIsSavedHidden()
    {
        var seeded = Seed("visible");
        using var server = Server();

        var answer = await Apply(server, Set(new SpoChangeDelete
        {
            Entity = Id(XaItem.SpoMetadata),
            Key = SpoWireValue.From(seeded.Id),
            Version = seeded.Version,
            Fields = [F("Name", "hidden on delete")],
        }));

        var entry = Assert.Single(answer.Entries);
        Assert.Equal(SpoRemoteEntryStatus.SavedHidden, entry.Status);
        Assert.Null(entry.Row);
        var stored = Read(seeded.Id)!;
        Assert.Equal("hidden on delete", stored.Name);
        Assert.True(stored.IsDeleted);
    }

    [Fact]
    public async Task AValueAServerHookSetsOnALaterPendingInsertIsAnswered()
    {
        var model = new SpoModelBuilder().AddModule<XaKeyModule>().Build(new SqliteProvider());
        using var server = Server(model);
        var line = new SpoChangeInsert
        {
            Entity = Id(XaKeyLine.SpoMetadata), Key = SpoWireValue.Null,
            Fields = [new SpoWireField(Num(XaKeyLine.SpoMetadata, nameof(XaKeyLine.Order)), SpoWireValue.FromPendingKey(1))],
        };
        var order = new SpoChangeInsert { Entity = Id(XaKeyOrder.SpoMetadata), Key = SpoWireValue.Null, Fields = [] };

        var answer = await Apply(server, Set(line, order));

        var saved = answer.Entries.Single(e => e.Index == 1);
        Assert.Equal(SpoRemoteEntryStatus.Saved, saved.Status);
        Assert.Equal("server", Value(saved.Row!, XaKeyOrder.SpoMetadata, nameof(XaKeyOrder.Code)));
    }

    // Orders the database marks "hidden" (a trigger, after the commit's own check of the reference) are not readable for the caller; their lines are.
    private sealed class HideMarkedOrders : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == XaKeyOrder.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<XaKeyOrder>(x => x.Mark != "hidden")
                : null;
    }

    [Fact]
    public void ALocalNewGeneratedKeyTargetUnderAReadFilterIsReferenced()
    {
        var model = new SpoModelBuilder().AddModule<XaKeyModule>().UseQueryFilter(new HideMarkedOrders()).Build(new SqliteProvider());
        using var client = model.OpenObjectSpace(db.ConnectionString);
        var order = client.CreateObject<XaKeyOrder>();
        order.Code = "order";
        var line = client.CreateObject<XaKeyLine>();
        line.Order = order;
        client.CommitChanges();
        Assert.Same(order, line.Order);
    }

    [Fact]
    public async Task AVisibleGeneratedKeyTargetUnderAReadFilterIsReferenced()
    {
        var model = new SpoModelBuilder().AddModule<XaKeyModule>().UseQueryFilter(new HideMarkedOrders()).Build(new SqliteProvider());
        var clientModel = new SpoModelBuilder().AddModule<XaKeyModule>().Define().BindRemote();
        await using var client = await SpoObjectSpace.OpenRemoteAsync(true, clientModel, new ApplyingRemote(() => Server(model)), [], null, false, default);
        var order = client.CreateObject<XaKeyOrder>();
        order.Code = "order";
        var line = client.CreateObject<XaKeyLine>();
        line.Order = order;

        await client.CommitChangesAsync();

        Assert.Same(order, line.Order);
    }

    [Fact]
    public async Task AVisibleRowThatReferencesAHiddenGeneratedKeyTargetDoesNotKeepTheDetachedTarget()
    {
        var model = new SpoModelBuilder().AddModule<XaKeyModule>().UseQueryFilter(new HideMarkedOrders()).Build(new SqliteProvider());
        using (Server(model)) { }
        db.Execute("""
            CREATE TRIGGER "xa_order_mark" AFTER INSERT ON "XaKeyOrder" BEGIN
                UPDATE "XaKeyOrder" SET "Mark" = 'hidden' WHERE "Id" = new."Id";
            END
            """);
        var clientModel = new SpoModelBuilder().AddModule<XaKeyModule>().Define().BindRemote();
        SpoRemoteCommitAnswer? result = null;
        await using var client = await SpoObjectSpace.OpenRemoteAsync(true, clientModel, new ApplyingRemote(() => Server(model), a => result = a), [], null, false, default);
        var order = client.CreateObject<XaKeyOrder>();
        order.Code = "order";
        var line = client.CreateObject<XaKeyLine>();
        line.Order = order;

        await client.CommitChangesAsync();

        Assert.Equal(SpoRemoteEntryStatus.SavedHidden, result!.Entries.Single(e => e.Index == 0).Status);
        Assert.Equal(SpoRemoteEntryStatus.Saved, result.Entries.Single(e => e.Index == 1).Status);
        Assert.True(line.Id > 0);
        Assert.Equal(0, order.Id);
        Assert.Null(line.Order);
        Assert.False(client.IsModified);
    }

    private async Task<(SpoObjectSpace Client, XaKeyOrder Order, XaKeyLine Line)> HiddenTargetScenarioAsync(Action<XaKeyLine> arm)
    {
        var model = new SpoModelBuilder().AddModule<XaKeyModule>().UseQueryFilter(new HideMarkedOrders()).Build(new SqliteProvider());
        using (Server(model)) { }
        db.Execute("""
            CREATE TRIGGER "xa_order_mark" AFTER INSERT ON "XaKeyOrder" WHEN new."Code" <> 'visible' BEGIN
                UPDATE "XaKeyOrder" SET "Mark" = 'hidden' WHERE "Id" = new."Id";
            END
            """);
        var clientModel = new SpoModelBuilder().AddModule<XaKeyModule>().Define().BindRemote();
        var client = await SpoObjectSpace.OpenRemoteAsync(true, clientModel, new ApplyingRemote(() => Server(model)), [], null, false, default);
        var order = client.CreateObject<XaKeyOrder>();
        order.Code = "order";
        var line = client.CreateObject<XaKeyLine>();
        line.Order = order;
        arm(line);
        return (client, order, line);
    }

    [Fact]
    public async Task AHandlerThatThrowsOnTheClearedReferenceDoesNotTurnTheStoredCommitIntoAFailedOne()
    {
        var (client, _, line) = await HiddenTargetScenarioAsync(l => l.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(XaKeyLine.Order) && l.Order is null)
                throw new InvalidOperationException("handler");
        });
        await using var _ = client;

        var failure = await Assert.ThrowsAsync<SpoAfterCommitException>(() => client.CommitChangesAsync());

        Assert.Contains(failure.InnerExceptions, f => f.Message == "handler");
        Assert.True(line.Id > 0);
        Assert.Null(line.Order);
        Assert.False(client.IsModified);
    }

    [Fact]
    public async Task ALaterSubscriberStillHearsTheClearedReferenceWhenAnEarlierOneThrows()
    {
        var heard = new List<string>();
        var (client, _, _) = await HiddenTargetScenarioAsync(l =>
        {
            l.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(XaKeyLine.Order))
                    throw new InvalidOperationException("first");
            };
            l.PropertyChanged += (_, e) => heard.Add(e.PropertyName!);
        });
        await using var _ = client;

        var failure = await Assert.ThrowsAsync<SpoAfterCommitException>(() => client.CommitChangesAsync());

        Assert.Contains(failure.InnerExceptions, f => f.Message == "first");
        Assert.Contains(nameof(XaKeyLine.Order), heard);
    }

    [Fact]
    public async Task AnEditAHandlerMakesOnTheClearedReferenceStaysPending()
    {
        var other = default(XaKeyOrder);
        var (client, _, line) = await HiddenTargetScenarioAsync(l => l.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(XaKeyLine.Order) && l.Order is null && other is not null)
                l.Order = other;
        });
        await using var _ = client;
        other = client.CreateObject<XaKeyOrder>();
        other.Code = "visible";
        await client.CommitChangesAsync();

        Assert.Same(other, line.Order);
        Assert.True(client.IsModified);
        await client.CommitChangesAsync();
        Assert.False(client.IsModified);
    }
}
