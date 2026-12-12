using System.Globalization;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class with a column of each kind the database fills: a default, a computed column and one a trigger writes.</summary>
[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e01")]
public partial class DvItem : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(3), SpoMaxLength(20), SpoDatabaseValue(SpoDatabaseValueOn.Insert)] public string? Stamp => GetPropertyValue(nameof(Stamp), ref stamp);
    private string? stamp;
    [SpoField(4), SpoDatabaseValue(SpoDatabaseValueOn.InsertOrUpdate)] public int? Doubled => GetPropertyValue(nameof(Doubled), ref doubled);
    private int? doubled;
    [SpoField(5), SpoDatabaseValue(SpoDatabaseValueOn.InsertOrUpdate)] public int Touched => GetPropertyValue(nameof(Touched), ref touched);
    private int touched;
    [SpoAlias] public bool IsDoubledBig => Doubled > 4;
}

/// <summary>A class whose database-filled column may stay empty, for a schema FrankenSPO creates.</summary>
[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e02")]
public partial class DvNote : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(2), SpoMaxLength(20), SpoDatabaseValue(SpoDatabaseValueOn.InsertOrUpdate)] public string? Echo => GetPropertyValue(nameof(Echo), ref echo);
    private string? echo;
}

/// <summary>The root of a parent-table hierarchy whose derived class has a required column the database fills.</summary>
[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e2a")]
public abstract partial class DvFilledDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e2b"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class DvFilledPlain : DvFilledDocument;

/// <summary>A parent-table class with a required database-filled value: its column in the shared table is nullable.</summary>
[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e2c"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class DvFilledStamped : DvFilledDocument
{
    [SpoField(2), SpoMaxLength(20), SpoDatabaseValue(SpoDatabaseValueOn.Insert)] public string Stamp => GetPropertyValue(nameof(Stamp), ref stamp);
    private string stamp = "";
}

public sealed class DvFilledModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DvFilledDocument.SpoMetadata, DvFilledPlain.SpoMetadata, DvFilledStamped.SpoMetadata];
}

/// <summary>An object of a non-persistent class: a commit accepts it in memory and tells its saved event.</summary>
[SpoNonPersistent]
public sealed partial class DvMemo : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class DvMixedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DvItem.SpoMetadata, DvMemo.SpoMetadata];
}

public sealed class DvModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DvItem.SpoMetadata];
}

[SpoDatabaseKey]
[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e03")]
public partial class DvGenerated : SPOLiteObject<int>
{
    private int? stamp;

    [SpoField(1), SpoDatabaseValue(SpoDatabaseValueOn.Insert)]
    public int? Stamp => GetPropertyValue(nameof(Stamp), ref stamp);
}

public sealed class DvGeneratedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DvGenerated.SpoMetadata];
}

public sealed class DvNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DvNote.SpoMetadata];
}

/// <summary>Columns the database fills (<c>[SpoDatabaseValue]</c>, card P1.F20.6, D-135).</summary>
public abstract class DatabaseValueTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    /// <summary>The table of <see cref="DvItem"/> as the application's own DDL makes it, with its default, computed column and triggers.</summary>
    protected abstract IReadOnlyList<string> ItemDdl { get; }

    protected abstract string GeneratedKeyColumn { get; }

    private SpoModel Items(ISpoFieldAccess? access = null)
    {
        var builder = new SpoModelBuilder().AddModule<DvModule>().UseTrace(_trace).UseSchemaMode(SpoSchemaMode.CheckOnly);
        if (access is not null)
            builder.UseFieldAccess(access);
        var model = builder.Build(NewProvider());
        foreach (var statement in ItemDdl)
            Db.Execute(statement);
        return model;
    }

    private static async Task Commit(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    private static DvItem Item(ISpoObjectSpace space, string name, int number)
    {
        var item = space.CreateObject<DvItem>(Guid.CreateVersion7());
        (item.Name, item.Number) = (name, number);
        return item;
    }

    private string[] Sql(string verb) => [.. _trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!.Sql).Where(s => s.StartsWith(verb, StringComparison.Ordinal))];

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheValuesOfTheFinalRowAreReadBackAndNoStatementWritesThem(bool async)
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 3);
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        _trace.Clear();

        await Commit(space, async);

        // The trigger's value, not the column's default of 1.
        Assert.Equal(("fresh", 6, 103), (item.Stamp, item.Doubled, item.Touched));
        Assert.Contains(nameof(DvItem.Touched), raised);
        Assert.False(space.IsModified);
        var insert = Assert.Single(Sql("INSERT"));
        Assert.DoesNotContain("Stamp", insert, StringComparison.Ordinal);
        Assert.DoesNotContain("Doubled", insert, StringComparison.Ordinal);
        Assert.DoesNotContain("Touched", insert, StringComparison.Ordinal);

        Db.Execute("UPDATE \"DvItem\" SET \"Stamp\" = 'moved'");
        item.Number = 10;
        _trace.Clear();
        await Commit(space, async);

        // Insert only: not read again. InsertOrUpdate: read again, after the trigger.
        Assert.Equal(("fresh", 20, 104), (item.Stamp, item.Doubled, item.Touched));
        var update = Assert.Single(Sql("UPDATE"));
        Assert.DoesNotContain("Touched", update, StringComparison.Ordinal);
        Assert.DoesNotContain("Stamp", Assert.Single(Sql("SELECT")), StringComparison.Ordinal);

        using var read = Open(model);
        Assert.Equal("a", read.Query<DvItem>().Single(i => i.Doubled == 20 && i.Stamp == "moved").Name);
    }

    [ConformanceFact]
    public void ReadBackUsesTheKeyFromTheInsert()
    {
        Db.Execute($"""CREATE TABLE "DvGenerated" ("Id" {GeneratedKeyColumn}, "Stamp" integer DEFAULT 47)""");
        var model = new SpoModelBuilder().AddModule<DvGeneratedModule>().UseTrace(_trace).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        using var space = Open(model);
        var item = space.CreateObject<DvGenerated>();
        _trace.Clear();

        space.CommitChanges();

        Assert.True(item.Id > 0);
        Assert.Equal(47, item.Stamp);
        Assert.DoesNotContain("Stamp", Assert.Single(Sql("INSERT")), StringComparison.Ordinal);
        Assert.Contains("Stamp", Assert.Single(Sql("SELECT")), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AFailedCommitAndARolledBackBlockLeaveTheEarlierValues()
    {
        var model = Items();
        using var space = Open(model);
        var first = Item(space, "a", 1);
        space.CommitChanges();
        first.Number = 50;
        var broken = Item(space, "b", 2);
        broken.Name = null!;

        Assert.ThrowsAny<Exception>(space.CommitChanges);

        Assert.Equal((2, 101), (first.Doubled, first.Touched));
        Assert.Equal((null, null, 0), (broken.Stamp, broken.Doubled, broken.Touched));

        broken.Name = "b";
        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges();
            Assert.Equal(100, first.Doubled);
            throw new InvalidOperationException();
        }));
        Assert.Equal((2, 101), (first.Doubled, first.Touched));
        Assert.Null(broken.Stamp);
        space.CommitChanges();
        Assert.Equal((100, 102, "fresh"), (first.Doubled, first.Touched, broken.Stamp));
    }

    [ConformanceFact]
    public void ARolledBackNestedBlockRestoresTheValuesTheOuterBlockReadBackAndACommittedOneKeepsItsOwn()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        var other = Item(space, "b", 5);
        space.CommitChanges();
        var (startDoubled, startTouched) = (item.Doubled, item.Touched);

        space.ExecuteInTransaction(_ =>
        {
            item.Number = 10;
            space.CommitChanges();
            var (outerDoubled, outerTouched) = (item.Doubled, item.Touched);
            Assert.Equal(20, outerDoubled);

            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                item.Number = 20;
                space.CommitChanges();
                Assert.Equal(40, item.Doubled);
                throw new InvalidOperationException();
            }));
            // The inner block's read-back values are gone; the outer block's own stay.
            Assert.Equal((outerDoubled, outerTouched), (item.Doubled, item.Touched));
            Assert.Equal(20, item.Number); // the rolled-back change is pending again, so the outer block's end writes it

            space.ExecuteInTransaction(_ =>
            {
                other.Number = 7;
                space.CommitChanges();
            });
            Assert.Equal(14, other.Doubled);
        });

        Assert.Equal(40, item.Doubled);
        Assert.NotEqual((startDoubled, startTouched), (item.Doubled, item.Touched));
        Assert.Equal(14, other.Doubled);
        using var read = Open(model);
        Assert.Equal([14, 40], read.Query<DvItem>().ToList().Select(static i => i.Doubled).Order().Select(static d => d!.Value).ToArray());
    }

    private sealed class Sink : ISpoServerChangeSink
    {
        public SpoServerChanges? Last { get; private set; }

        public void ServerChanged(SpoServerChanges changes) => Last = changes;
    }

    [ConformanceFact]
    public void TheServerChangesCarryWhatWasReadBack()
    {
        var sink = new Sink();
        var model = new SpoModelBuilder().AddModule<DvNoteModule>().UseServerChangeSink(sink).Build(NewProvider());
        using var space = Open(model);
        var note = space.CreateObject<DvNote>();
        space.CommitChanges();
        Db.Execute("UPDATE \"DvNote\" SET \"Echo\" = 'set'");
        note.Number = 2;

        space.CommitChanges();

        var number = DvNote.SpoMetadata.Properties.Single(static p => p.ClrName == nameof(DvNote.Echo)).Number;
        Assert.Equal("set", Assert.Single(sink.Last!.Entries).Fields.Single(f => f.Field == number).Value);
    }

    private sealed class NoRead(string property) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == property ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void ADeniedColumnIsNotReadBackAndStaysUnread()
    {
        var model = Items(new NoRead(nameof(DvItem.Doubled)));
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(static b => b.UserId = "alice"));
        var item = Item(space, "a", 3);
        _trace.Clear();

        space.CommitChanges();

        Assert.DoesNotContain("Doubled", Assert.Single(Sql("SELECT")), StringComparison.Ordinal);
        Assert.Equal(103, item.Touched);
        Assert.ThrowsAny<Exception>(() => item.Doubled);
    }

    [ConformanceFact]
    public void ABulkUpdateOfADatabaseFilledColumnIsNotPossibleAndOthersAre()
    {
        var model = Items();
        using var space = Open(model);
        Item(space, "a", 1);
        space.CommitChanges();

        Assert.Equal(1, space.Query<DvItem>().ExecuteUpdate(s => s.Set(i => i.Number, 4)));
        using var read = Open(model);
        Assert.Equal(8, read.Query<DvItem>().Single().Doubled);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheReadBackCarriesTheTenantInTenantMode(bool tenants)
    {
        var builder = new SpoModelBuilder().AddModule<DvNoteModule>().UseTrace(_trace);
        if (tenants)
            builder.UseTenantMode();
        var model = builder.Build(NewProvider());
        var tenant = Guid.CreateVersion7();
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenants ? tenant : null));
        var note = space.CreateObject<DvNote>();
        _trace.Clear();

        space.CommitChanges();

        Assert.Null(note.Echo);
        var read = Assert.Single(Sql("SELECT"));
        Assert.Contains("\"Echo\"", read, StringComparison.Ordinal);
        Assert.Equal(tenants, read.Contains("\"TenantId\"", StringComparison.Ordinal));
        Db.Execute("UPDATE \"DvNote\" SET \"Echo\" = 'set'");
        note.Number = 2;
        space.CommitChanges();
        Assert.Equal("set", note.Echo);
        var check = new SpoModelBuilder().AddModule<DvNoteModule>().UseSchemaMode(SpoSchemaMode.CheckOnly);
        if (tenants)
            check.UseTenantMode();
        Db.OpenObjectSpace(check.Build(NewProvider()), SpoExecutionContext.Create(b => b.TenantId = tenants ? tenant : null)).Dispose();
    }

    [ConformanceFact]
    public void AnAliasOfAReadBackValueIsNotifiedAfterTheValue()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 3);
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        space.CommitChanges();

        Assert.True(item.IsDoubledBig);
        var doubled = raised.IndexOf(nameof(DvItem.Doubled));
        Assert.True(doubled >= 0);
        Assert.True(raised.IndexOf(nameof(DvItem.IsDoubledBig)) > doubled);
    }

    [ConformanceFact]
    public void AChangeAHandlerMakesWhileAValueIsReadBackStaysPending()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        space.CommitChanges();
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DvItem.Doubled) && item.Number != 99)
                item.Number = 99;
        };
        item.Number = 4;

        space.CommitChanges();

        Assert.Equal(99, item.Number);
        Assert.True(space.IsModified);
        space.CommitChanges();
        using var read = Open(model);
        var stored = read.Query<DvItem>().Single();
        Assert.Equal((99, (int?)198), (stored.Number, stored.Doubled));
    }

    [ConformanceFact]
    public void AHandlerThatThrowsWhileARolledBackBlockRestoresReadBackValuesLeavesEveryValueRestored()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        space.CommitChanges();
        item.Number = 50;
        var restoring = false;
        item.PropertyChanged += (_, e) =>
        {
            if (restoring && e.PropertyName == nameof(DvItem.Doubled))
                throw new FormatException("handler");
        };

        Assert.ThrowsAny<Exception>(() => space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges();
            restoring = true;
            throw new InvalidOperationException();
        }));
        restoring = false;

        Assert.Equal((2, 101), (item.Doubled, item.Touched));
        space.CommitChanges();
        Assert.Equal((100, 102), (item.Doubled, item.Touched));
    }

    [ConformanceFact]
    public void ANullInARequiredDatabaseFilledDerivedColumnIsTheTypedErrorOnLoad()
    {
        var model = new SpoModelBuilder().AddModule<DvFilledModule>().Build(NewProvider());
        Guid id;
        using (var space = Open(model))
        {
            var plain = space.CreateObject<DvFilledPlain>();
            plain.Number = "P-1";
            space.CommitChanges();
            id = plain.Id;
        }
        Db.Execute($"UPDATE \"DvFilledDocument\" SET \"spo_type\" = {Db.GuidLiteral(DvFilledStamped.SpoMetadata.Id.Value)} WHERE \"Id\" = {Db.GuidLiteral(id)}");

        using (var space = Open(model))
        {
            var error = Assert.Throws<SpoValueException>(() => space.GetObjectByKey<DvFilledStamped>(new SpoKeyValue(id)));
            Assert.Equal(SpoValueException.NullInNotNullCode, error.Code);
        }
        using (var space = Open(model))
        {
            var error = Assert.Throws<SpoValueException>(() => space.Query<DvFilledDocument>().ToList());
            Assert.Equal(SpoValueException.NullInNotNullCode, error.Code);
        }
    }

    [ConformanceFact]
    public void AChangeAReadBackHandlerMakesIsNotPartOfTheServerChangesOfTheCommit()
    {
        var sink = new Sink();
        var model = new SpoModelBuilder().AddModule<DvModule>().UseServerChangeSink(sink).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        foreach (var statement in ItemDdl)
            Db.Execute(statement);
        using var space = Open(model);
        var first = Item(space, "a", 1);
        space.CommitChanges();
        var second = Item(space, "b", 4);
        first.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DvItem.Doubled) && second.Number != 99)
                second.Number = 99;
        };
        first.Number = 10;

        space.CommitChanges();

        var number = DvItem.SpoMetadata.Properties.Single(static p => p.ClrName == nameof(DvItem.Number)).Number;
        var entry = Assert.Single(sink.Last!.Entries, e => Equals(e.Key.ValueAt(0), second.Id));
        Assert.DoesNotContain(entry.Fields, f => f.Field == number); // the handler's change is pending, not something the server did
        Assert.Equal(99, second.Number);
        Assert.True(space.IsModified);
    }

    [ConformanceFact]
    public void AReadBackHandlerThatThrowsDoesNotSkipTheOthersOrTheCommittedEvent()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        space.CommitChanges();
        var raised = new List<string?>();
        var committed = 0;
        space.Committed += (_, _) => committed++;
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DvItem.Doubled) or nameof(DvItem.Touched))
            {
                raised.Add(e.PropertyName);
                if (raised.Count == 1)
                    throw new FormatException("handler");
            }
        };
        item.Number = 50;

        var error = Assert.Throws<SpoAfterCommitException>(() => space.CommitChanges());

        Assert.IsType<FormatException>(Assert.Single(error.InnerExceptions));
        Assert.Equal(2, raised.Count);
        Assert.Equal(1, committed);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void AReadBackHandlerThatThrowsInABlockIsReportedOnlyAfterTheBlockCommitted()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DvItem.Doubled))
                throw new FormatException("handler");
        };

        var error = Assert.Throws<SpoAfterCommitException>(() => space.ExecuteInTransaction(_ => space.CommitChanges()));

        Assert.IsType<FormatException>(Assert.Single(error.InnerExceptions));
        using var read = Open(model);
        Assert.Equal("a", Assert.Single(read.Query<DvItem>()).Name); // the block committed, as the exception says
    }

    [ConformanceFact]
    public void AReadBackHandlerThatThrowsInABlockThatFailsLeavesTheBlocksOwnExceptionAndNoRows()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DvItem.Doubled))
                throw new FormatException("handler");
        };

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges(); // the handler's failure waits for the block's commit, which never comes
            throw new InvalidOperationException();
        }));

        using var read = Open(model);
        Assert.Empty(read.Query<DvItem>());
    }

    [ConformanceFact]
    public void AReadBackFailureOfASavepointThatWasTakenBackLeavesTheBlocksCommitWithoutAnError()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DvItem.Doubled))
                throw new FormatException("handler");
        };

        // The inner block's writes and so its failure are gone; the outer block catches the exception and commits nothing to report.
        space.ExecuteInTransaction(_ =>
        {
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                space.CommitChanges();
                throw new InvalidOperationException();
            }));
        });

        using var read = Open(model);
        Assert.Empty(read.Query<DvItem>()); // the savepoint took the row back
    }

    [ConformanceFact]
    public void AReadBackFailureOfACommitMadeWhileASavepointRestoresValuesIsStillReported()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        space.CommitChanges();
        var restoring = false;
        DvItem? other = null;
        item.PropertyChanged += (_, e) =>
        {
            if (restoring && e.PropertyName == nameof(DvItem.Doubled) && other is null)
            {
                other = Item(space, "b", 2);
                other.PropertyChanged += (_, e2) =>
                {
                    if (e2.PropertyName == nameof(DvItem.Doubled))
                        throw new FormatException("later");
                };
                space.CommitChanges(); // writes on the outer layer, which the savepoint did not take back
            }
        };
        item.Number = 50;

        var error = Assert.Throws<SpoAfterCommitException>(() => space.ExecuteInTransaction(_ =>
        {
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                space.CommitChanges();
                restoring = true;
                throw new InvalidOperationException();
            }));
            restoring = false;
        }));

        Assert.Contains(error.InnerExceptions, static e => e is FormatException);
        using var read = Open(model);
        Assert.Contains(read.Query<DvItem>().ToList(), static i => i.Name == "b");
    }

    [ConformanceFact]
    public void AnInMemoryHookFailureOfASavepointThatWasTakenBackIsStillReported()
    {
        var model = new SpoModelBuilder().AddModule<DvMixedModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        foreach (var statement in ItemDdl)
            Db.Execute(statement);
        using var space = Open(model);
        space.ObjectSaved += (_, e) =>
        {
            if (e.Object is DvMemo)
                throw new ArgumentException("saved");
        };

        // The memo stays accepted when the savepoint is undone, so its hook never runs again: the failure is the only report of it.
        var error = Assert.Throws<SpoAfterCommitException>(() => space.ExecuteInTransaction(_ =>
        {
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                space.CreateObject<DvMemo>().Text = "m";
                space.CommitChanges();
                throw new InvalidOperationException();
            }));
        }));

        Assert.IsType<ArgumentException>(Assert.Single(error.InnerExceptions));
    }

    [ConformanceFact]
    public void ASharedExceptionFromAnInMemoryHookAndATakenBackWriteIsReportedOnce()
    {
        var model = new SpoModelBuilder().AddModule<DvMixedModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        foreach (var statement in ItemDdl)
            Db.Execute(statement);
        using var space = Open(model);
        var shared = new ArgumentException("shared"); // one instance thrown from both places
        space.ObjectSaved += (_, e) =>
        {
            if (e.Object is DvMemo)
                throw shared;
        };

        var error = Assert.Throws<SpoAfterCommitException>(() => space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<DvMemo>().Text = "m";
            space.CommitChanges(); // the in-memory hook fails on the outer layer
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                var item = Item(space, "a", 1);
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(DvItem.Doubled))
                        throw shared;
                };
                space.CommitChanges(); // the read-back failure of a write the savepoint takes back
                throw new InvalidOperationException();
            }));
        }));

        Assert.Same(shared, Assert.Single(error.InnerExceptions));
    }

    [ConformanceFact]
    public void AReadBackFailureSurvivesAnInMemoryHookFailureInTheSameBlock()
    {
        var model = new SpoModelBuilder().AddModule<DvMixedModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        foreach (var statement in ItemDdl)
            Db.Execute(statement);
        using var space = Open(model);
        var item = Item(space, "a", 1);
        space.CreateObject<DvMemo>().Text = "m";
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DvItem.Doubled))
                throw new FormatException("read-back");
        };
        space.ObjectSaved += (_, e) =>
        {
            if (e.Object is DvMemo)
                throw new ArgumentException("saved");
        };

        var error = Assert.Throws<SpoAfterCommitException>(() => space.ExecuteInTransaction(_ => space.CommitChanges()));

        Assert.Contains(error.InnerExceptions, static e => e is FormatException);
        Assert.Contains(error.InnerExceptions, static e => e is ArgumentException);
    }

    [ConformanceFact]
    public void AReadBackSubscriberThatThrowsDoesNotSkipTheNextSubscriberOrTheAliasNotification()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        var seen = new List<string?>();
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DvItem.Doubled))
                throw new FormatException("first");
        };
        item.PropertyChanged += (_, e) => seen.Add(e.PropertyName);

        var error = Assert.Throws<SpoAfterCommitException>(() => space.CommitChanges());

        Assert.IsType<FormatException>(Assert.Single(error.InnerExceptions));
        Assert.Contains(nameof(DvItem.Doubled), seen);
        Assert.Contains(nameof(DvItem.IsDoubledBig), seen);
    }

    [ConformanceFact]
    public void AHandlerThatThrowsWhileARolledBackBlockRestoresStillNotifiesTheOtherRestoredValues()
    {
        var model = Items();
        using var space = Open(model);
        var item = Item(space, "a", 1);
        space.CommitChanges();
        item.Number = 50;
        var restoring = false;
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) =>
        {
            if (restoring && e.PropertyName is nameof(DvItem.Doubled) or nameof(DvItem.Touched))
            {
                raised.Add(e.PropertyName);
                if (raised.Count == 1)
                    throw new FormatException("handler");
            }
        };

        var error = Assert.ThrowsAny<Exception>(() => space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges();
            restoring = true;
            throw new InvalidOperationException();
        }));
        restoring = false;

        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(2, raised.Count);
    }
}
