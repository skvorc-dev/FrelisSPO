using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52001")]
public partial class DgTarget : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("Dg-Parts"), SpoAggregated] public partial SpoCollection<DgPart> Parts { get; }

    [SpoAssociation("Dg-Labels")] public partial SpoCollection<DgLabel> Labels { get; }
}

/// <summary>Refers to a target through two associations.</summary>
[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52002")]
public partial class DgReferrer : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("Dg-First")] public partial DgTarget? First { get; set; }

    [SpoField(3), SpoAssociation("Dg-Second")] public partial DgTarget? Second { get; set; }
}

/// <summary>A third association, from a class without soft delete.</summary>
[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52003")]
public partial class DgOther : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("Dg-Other")] public partial DgTarget? Target { get; set; }
}

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52004")]
public partial class DgPart : SPOBaseObject
{
    [SpoField(1), SpoAssociation("Dg-Parts")] public partial DgTarget Owner { get; set; }
}

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52005")]
public partial class DgLabel : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoAssociation("Dg-Labels")] public partial SpoCollection<DgTarget> Targets { get; }
}

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52006")]
public partial class DgLiteTarget : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52007")]
public partial class DgLiteReferrer : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("Dg-Lite")] public partial DgLiteTarget? Target { get; set; }
}

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b5200d")]
[SpoMaxLength(32)]
public partial class DgTextReferrer : SPOLiteObject<string>
{
    [SpoField(1), SpoAssociation("Dg-Text")] public partial DgLiteTarget? Target { get; set; }
}

public sealed class TextDeleteGuardModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DgLiteTarget.SpoMetadata, DgTextReferrer.SpoMetadata];
}

/// <summary>A cycle of two classes: the reference of A is optional, the one of B required.</summary>
[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52008")]
public partial class DgNodeA : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("Dg-AB")] public partial DgNodeB? B { get; set; }
}

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b52009")]
public partial class DgNodeB : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("Dg-BA")] public partial DgNodeA A { get; set; }
}

[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b5200a")]
public partial class DgWideTarget : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>Thirty-one associations that refer to one class: one more than a guard statement asks for.</summary>
[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b5200b")]
public partial class DgWide : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("DgWide-01")] public partial DgWideTarget? R01 { get; set; }

    [SpoField(2), SpoAssociation("DgWide-02")] public partial DgWideTarget? R02 { get; set; }

    [SpoField(3), SpoAssociation("DgWide-03")] public partial DgWideTarget? R03 { get; set; }

    [SpoField(4), SpoAssociation("DgWide-04")] public partial DgWideTarget? R04 { get; set; }

    [SpoField(5), SpoAssociation("DgWide-05")] public partial DgWideTarget? R05 { get; set; }

    [SpoField(6), SpoAssociation("DgWide-06")] public partial DgWideTarget? R06 { get; set; }

    [SpoField(7), SpoAssociation("DgWide-07")] public partial DgWideTarget? R07 { get; set; }

    [SpoField(8), SpoAssociation("DgWide-08")] public partial DgWideTarget? R08 { get; set; }

    [SpoField(9), SpoAssociation("DgWide-09")] public partial DgWideTarget? R09 { get; set; }

    [SpoField(10), SpoAssociation("DgWide-10")] public partial DgWideTarget? R10 { get; set; }

    [SpoField(11), SpoAssociation("DgWide-11")] public partial DgWideTarget? R11 { get; set; }

    [SpoField(12), SpoAssociation("DgWide-12")] public partial DgWideTarget? R12 { get; set; }

    [SpoField(13), SpoAssociation("DgWide-13")] public partial DgWideTarget? R13 { get; set; }

    [SpoField(14), SpoAssociation("DgWide-14")] public partial DgWideTarget? R14 { get; set; }

    [SpoField(15), SpoAssociation("DgWide-15")] public partial DgWideTarget? R15 { get; set; }

    [SpoField(16), SpoAssociation("DgWide-16")] public partial DgWideTarget? R16 { get; set; }

    [SpoField(17), SpoAssociation("DgWide-17")] public partial DgWideTarget? R17 { get; set; }

    [SpoField(18), SpoAssociation("DgWide-18")] public partial DgWideTarget? R18 { get; set; }

    [SpoField(19), SpoAssociation("DgWide-19")] public partial DgWideTarget? R19 { get; set; }

    [SpoField(20), SpoAssociation("DgWide-20")] public partial DgWideTarget? R20 { get; set; }

    [SpoField(21), SpoAssociation("DgWide-21")] public partial DgWideTarget? R21 { get; set; }

    [SpoField(22), SpoAssociation("DgWide-22")] public partial DgWideTarget? R22 { get; set; }

    [SpoField(23), SpoAssociation("DgWide-23")] public partial DgWideTarget? R23 { get; set; }

    [SpoField(24), SpoAssociation("DgWide-24")] public partial DgWideTarget? R24 { get; set; }

    [SpoField(25), SpoAssociation("DgWide-25")] public partial DgWideTarget? R25 { get; set; }

    [SpoField(26), SpoAssociation("DgWide-26")] public partial DgWideTarget? R26 { get; set; }

    [SpoField(27), SpoAssociation("DgWide-27")] public partial DgWideTarget? R27 { get; set; }

    [SpoField(28), SpoAssociation("DgWide-28")] public partial DgWideTarget? R28 { get; set; }

    [SpoField(29), SpoAssociation("DgWide-29")] public partial DgWideTarget? R29 { get; set; }

    [SpoField(30), SpoAssociation("DgWide-30")] public partial DgWideTarget? R30 { get; set; }

    [SpoField(31), SpoAssociation("DgWide-31")] public partial DgWideTarget? R31 { get; set; }
}

/// <summary>A reference the database declares no foreign key for.</summary>
[SpoEntity("cf8e9167-a2e3-4ec5-a0d7-d293a4b5200c")]
public partial class DgLoose : SPOBaseObject
{
    [SpoField(1), SpoAssociation("Dg-Loose", ForeignKey = false)] public partial DgTarget? Target { get; set; }
}

public sealed class DeletedReferenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        DgTarget.SpoMetadata, DgReferrer.SpoMetadata, DgPart.SpoMetadata, DgLabel.SpoMetadata, DgLoose.SpoMetadata, DgNodeA.SpoMetadata, DgNodeB.SpoMetadata,
    ];
}

public sealed class WideGuardModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DgWideTarget.SpoMetadata, DgWide.SpoMetadata];
}

public sealed class DeleteGuardModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        DgTarget.SpoMetadata, DgReferrer.SpoMetadata, DgOther.SpoMetadata, DgPart.SpoMetadata, DgLabel.SpoMetadata,
        DgLiteTarget.SpoMetadata, DgLiteReferrer.SpoMetadata, DgNodeA.SpoMetadata, DgNodeB.SpoMetadata,
    ];
}

/// <summary>
/// The guard in front of a real delete (D-83, card P1.F5c.7): a row that goes for good must not be referred to. And cycles of
/// references with an optional reference: the optional one is set by an update behind the inserts.
/// </summary>
public abstract class DeleteGuardTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _log = [];
    private readonly RecordingTrace _trace = new();

    // The wrapper records every write, in order. It has no one-statement probe, so the guard asks it per association.
    private SpoModel Model() => new SpoModelBuilder().AddModule<DeleteGuardModule>()
        .Build(CommitFaultProvider.Wrap(NewProvider(), onWrite: w => _log.Add(w.Split(':')[0])));

    // The provider itself, with a trace: what really goes to the database.
    private SpoModel Traced() => new SpoModelBuilder().AddModule<DeleteGuardModule>().UseTrace(_trace).Build(NewProvider());

    private List<SpoTraceCommand> GuardStatements() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command!.Sql.Contains("CASE WHEN EXISTS", StringComparison.Ordinal)).Select(e => e.Command!)];

    // A target with `referrers` objects on each of the three associations that refer to it.
    private Guid Seed(SpoModel model, int referrers)
    {
        using var space = Open(model);
        var target = space.CreateObject<DgTarget>();
        target.Name = "target";
        for (var n = 0; n < referrers; n++)
        {
            var first = space.CreateObject<DgReferrer>();
            (first.Number, first.First) = (n, target);
            var second = space.CreateObject<DgReferrer>();
            (second.Number, second.Second) = (1000 + n, target);
            space.CreateObject<DgOther>(n + 1).Target = target;
        }
        space.CommitChanges();
        _log.Clear();
        _trace.Clear();
        return target.Id;
    }

    private static void MarkPurge(ISpoObjectSpace space, DgTarget target)
    {
        space.Delete(target);
        space.Purge(target);
    }

    // ---- A soft delete clears nothing ----

    [ConformanceFact]
    public void ASoftDeletedTargetIsStillReturnedThroughAReference()
    {
        var model = Model();
        var id = Seed(model, 1);
        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<DgTarget>(id)!);
            space.CommitChanges(); // a soft delete: no guard, and no reference is cleared
        }

        using (var space = Open(model))
        {
            var referrer = space.Query<DgReferrer>().Single(r => r.Number == 0);
            Assert.Equal("target", referrer.First!.Name);
            Assert.True(referrer.First.IsDeleted);
            Assert.Equal(id, space.GetObjectByKey<DgOther>(1)!.Target!.Id);
        }
    }

    // ---- The guard ----

    [ConformanceFact]
    public void APurgeOfAReferencedRowIsRefusedByOneStatementThatNamesTheClassesAndFiveKeysEach()
    {
        var model = Traced();
        var id = Seed(model, 100); // 300 referrers over three associations
        using (var space = Open(model))
        {
            var target = space.GetObjectByKey<DgTarget>(id)!;
            MarkPurge(space, target); // no referrer is in memory: the database is asked
            _trace.Clear();

            var error = Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges());

            Assert.Single(GuardStatements()); // one statement for the three associations
            Assert.Equal("SPO1110", error.Code);
            Assert.EndsWith("DgTarget", error.Entity, StringComparison.Ordinal);
            Assert.Equal(id, error.Key.ValueAt(0));
            Assert.Same(target, error.Object);
            Assert.Equal(["DgOther", "DgReferrer"], error.Referrers.Select(r => r.Entity[(r.Entity.LastIndexOf('.') + 1)..]).Order(StringComparer.Ordinal));
            Assert.All(error.Referrers, r => Assert.Equal(5, r.Keys.Count));
            Assert.Equal([1, 2, 3, 4, 5], error.Referrers.Single(r => r.Entity.EndsWith("DgOther", StringComparison.Ordinal)).Keys.Select(k => k.ValueAt(0)));
            Assert.Contains("DgReferrer", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(id.ToString(), error.Message, StringComparison.OrdinalIgnoreCase); // classes in the message, keys in the properties
            Assert.True(space.IsModified); // still marked
        }

        using var check = Open(model);
        Assert.False(check.GetObjectByKey<DgTarget>(id)!.IsDeleted); // nothing was written, not even the delete mark
    }

    [ConformanceFact]
    public void ReferencedObjectErrorReportsTextKeysInStableOrder()
    {
        const string decomposed = "e\u0301";
        const string composed = "\u00e9";
        Assert.Equal(0, CultureInfo.GetCultureInfo("en-US").CompareInfo.Compare(decomposed, composed));

        using var model = new SpoModelBuilder().AddModule<TextDeleteGuardModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            var target = seed.CreateObject<DgLiteTarget>(1);
            seed.CreateObject<DgTextReferrer>("a").Target = target;
            seed.CreateObject<DgTextReferrer>("Z").Target = target;
            seed.CreateObject<DgTextReferrer>(decomposed).Target = target;
            seed.CreateObject<DgTextReferrer>(composed).Target = target;
            seed.CommitChanges();
        }

        using var space = Open(model);
        space.Delete(space.GetObjectByKey<DgLiteTarget>(1)!);

        var refusal = Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
        var referrer = Assert.Single(refusal.Referrers);
        Assert.Equal(["Z", "a", decomposed, composed], referrer.Keys.Select(key => key.ValueAt(0)));
    }

    [ConformanceFact]
    public void AReferrerInMemoryIsFoundBeforeAnythingIsWritten()
    {
        var model = Traced();
        var id = Seed(model, 1);
        using var space = Open(model);
        var target = space.GetObjectByKey<DgTarget>(id)!;
        var referrer = space.Query<DgReferrer>().Single(r => r.Number == 0);
        var created = space.CreateObject<DgReferrer>();
        (created.Number, created.Second) = (7, target); // a new object counts too
        MarkPurge(space, target);
        _trace.Clear();

        var error = Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges());

        // Found in memory: the database is not asked, and no transaction wrote anything. (The commit did read what the target owns.)
        Assert.Empty(GuardStatements());
        Assert.DoesNotContain(_trace.Entries, e => e.Id == SpoTraceEvent.CommandStart
            && e.Command!.Operation is SpoTraceOperation.Insert or SpoTraceOperation.Update or SpoTraceOperation.Delete);
        var referring = Assert.Single(error.Referrers);
        Assert.EndsWith("DgReferrer", referring.Entity, StringComparison.Ordinal);
        Assert.Contains(referrer.Id, referring.Keys.Select(k => k.ValueAt(0)));
        Assert.Contains(created.Id, referring.Keys.Select(k => k.ValueAt(0)));
    }

    [ConformanceFact]
    public void AHardDeleteOfAReferencedLiteRowIsRefusedAndNothingIsWritten()
    {
        var model = Model();
        using (var space = Open(model))
        {
            var target = space.CreateObject<DgLiteTarget>(1);
            target.Name = "lite";
            space.CreateObject<DgLiteReferrer>(10).Target = target;
            space.CommitChanges();
        }
        _log.Clear();

        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<DgLiteTarget>(1)!);

            var error = Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges());

            var referring = Assert.Single(error.Referrers);
            Assert.EndsWith("DgLiteReferrer", referring.Entity, StringComparison.Ordinal);
            Assert.Equal([10], referring.Keys.Select(k => k.ValueAt(0)));
            Assert.Empty(_log);
        }

        using var check = Open(model);
        Assert.NotNull(check.GetObjectByKey<DgLiteTarget>(1));
    }

    [ConformanceFact]
    public void ASoftDeletedReferrerBlocksAndOneDeletedForGoodInTheSameCommitDoesNot()
    {
        var model = Model();
        var id = Seed(model, 1);
        using var space = Open(model);
        var target = space.GetObjectByKey<DgTarget>(id)!;
        var referrers = space.Query<DgReferrer>().ToList();
        var other = space.GetObjectByKey<DgOther>(1)!;

        // The referrers are soft-deleted in the same commit: their rows stay and still hold the key.
        space.Delete(referrers);
        space.Delete(other);
        MarkPurge(space, target);
        var error = Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges());
        Assert.EndsWith("DgReferrer", Assert.Single(error.Referrers).Entity, StringComparison.Ordinal); // the lite referrer goes for good

        // Purged in the same commit, they go first by statement order and block nothing.
        foreach (var referrer in referrers)
            space.Purge(referrer);
        _log.Clear();
        space.CommitChanges();

        Assert.Equal("delete DgTarget", _log[^1]);
        Assert.Equal(4, _log.Count(l => l.StartsWith("delete", StringComparison.Ordinal)));
        Assert.Null(space.Query<DgTarget>().IncludeDeleted().SingleOrDefault());
    }

    [ConformanceFact]
    public void AReferrerThatWasSoftDeletedEarlierBlocksThePurge()
    {
        var model = Model();
        var id = Seed(model, 1);
        using (var space = Open(model))
        {
            space.Delete(space.Query<DgReferrer>().ToList());
            space.Delete(space.GetObjectByKey<DgOther>(1)!);
            space.CommitChanges();
        }

        using var purge = Open(model);
        MarkPurge(purge, purge.GetObjectByKey<DgTarget>(id)!);

        var error = Assert.Throws<SpoReferencedObjectException>(purge.CommitChanges);
        Assert.Equal(2, Assert.Single(error.Referrers).Keys.Count); // both soft-deleted referrers, found in the database
    }

    [ConformanceFact]
    public void AReferrerThatIsMovedAwayInTheSameCommitDoesNotBlock()
    {
        var model = Model();
        var id = Seed(model, 1);
        using var space = Open(model);
        var target = space.GetObjectByKey<DgTarget>(id)!;
        foreach (var referrer in space.Query<DgReferrer>().ToList())
            (referrer.First, referrer.Second) = (null, null);
        space.GetObjectByKey<DgOther>(1)!.Target = null;
        MarkPurge(space, target);

        space.CommitChanges(); // the updates are written in front of the delete, and the guard sees them

        Assert.Null(space.Query<DgTarget>().IncludeDeleted().SingleOrDefault());
        Assert.Equal(2, space.Query<DgReferrer>().Count());
    }

    [ConformanceFact]
    public void WhatTheObjectOwnsAndItsLinksNeverBlock()
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            var target = space.CreateObject<DgTarget>();
            target.Name = "owner";
            space.CreateObject<DgPart>().Owner = target;
            var label = space.CreateObject<DgLabel>();
            label.Text = "blue";
            target.Labels.Add(label);
            space.CommitChanges();
            id = target.Id;
        }
        _log.Clear();

        using (var space = Open(model))
        {
            MarkPurge(space, space.GetObjectByKey<DgTarget>(id)!);
            space.CommitChanges();
        }

        Assert.Equal(["delete DgLabels", "delete DgPart", "delete DgTarget"], _log.Where(l => l.StartsWith("delete", StringComparison.Ordinal)));
        using var check = Open(model);
        Assert.Equal("blue", check.Query<DgLabel>().Single().Text); // the other end of the link stays
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void MoreAssociationsThanOneStatementHoldsAreAskedInASecondStatement(bool providerItself)
    {
        // Thirty-one associations refer to the target; a statement asks for thirty. The row is referred to only through the
        // thirty-first, which the second statement finds. Through a wrapper each association is asked on its own.
        var builder = new SpoModelBuilder().AddModule<WideGuardModule>();
        var model = providerItself
            ? builder.UseTrace(_trace).Build(NewProvider())
            : builder.Build(CommitFaultProvider.Wrap(NewProvider(), onWrite: w => _log.Add(w.Split(':')[0])));
        using (var space = Open(model))
        {
            var target = space.CreateObject<DgWideTarget>(1);
            target.Name = "wide";
            space.CreateObject<DgWide>(7).R31 = target;
            space.CreateObject<DgWideTarget>(2).Name = "free";
            space.CommitChanges();
        }
        _trace.Clear();
        _log.Clear();

        using (var space = Open(model))
        {
            space.Delete(space.GetObjectByKey<DgWideTarget>(1)!);

            var error = Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges());

            var referring = Assert.Single(error.Referrers);
            Assert.EndsWith("DgWide", referring.Entity, StringComparison.Ordinal);
            Assert.Equal([7], referring.Keys.Select(k => k.ValueAt(0)));
            if (providerItself)
            {
                var statements = GuardStatements();
                Assert.Equal(2, statements.Count);
                Assert.Equal([30, 1], statements.Select(s => s.Parameters.Count));
            }
            Assert.Empty(_log);
        }

        // A row that nothing refers to passes both statements and is deleted.
        using (var space = Open(model))
        {
            _trace.Clear();
            space.Delete(space.GetObjectByKey<DgWideTarget>(2)!);
            space.CommitChanges();
            if (providerItself)
                Assert.Equal(2, GuardStatements().Count);
            Assert.Null(space.GetObjectByKey<DgWideTarget>(2));
        }
    }

    [ConformanceFact]
    public void TheErrorIsTranslatedIntoFourLanguages()
    {
        var model = Model();
        var id = Seed(model, 1);
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (culture, expected) in new[] { ("en", "cannot be deleted for good"), ("de", "nicht endgültig gelöscht"), ("hr", "ne može se trajno obrisati"), ("es", "no se puede eliminar definitivamente") })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                using var space = Open(model);
                MarkPurge(space, space.GetObjectByKey<DgTarget>(id)!);
                Assert.Contains(expected, Assert.Throws<SpoReferencedObjectException>(space.CommitChanges).Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    // A new object that was deleted again has no row, so the message does not speak of deleting a stored one.
    [ConformanceFact]
    public void TheMessageForADeletedNewObjectIsItsOwnInFourLanguages()
    {
        var model = DeletedReferences();
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (culture, expected, stored) in new[]
            {
                ("en", "deleted before it was ever saved", "cannot be deleted for good"),
                ("de", "gelöscht, bevor es je gespeichert wurde", "nicht endgültig gelöscht"),
                ("hr", "obrisan je prije nego što je ikad spremljen", "ne može se trajno obrisati"),
                ("es", "se eliminó antes de guardarse", "no se puede eliminar definitivamente"),
            })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                using var space = Open(model);
                var target = space.CreateObject<DgTarget>();
                var referrer = space.CreateObject<DgReferrer>();
                (referrer.Number, referrer.First) = (1, target);
                space.Delete(target);
                var refused = Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
                Assert.Equal("SPO1110", refused.Code);
                Assert.Contains(expected, refused.Message, StringComparison.Ordinal);
                Assert.Contains("SPO1110", refused.Message, StringComparison.Ordinal);
                Assert.Contains("DgReferrer", refused.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(stored, refused.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    // ---- Cycles ----

    [ConformanceFact]
    public void TwoNewObjectsThatReferToEachOtherAreTwoInsertsAndOneUpdate()
    {
        var model = Model();
        Guid a, b;
        using (var space = Open(model))
        {
            // B is created first, and needs A first: its reference is required.
            var nodeB = space.CreateObject<DgNodeB>();
            nodeB.Name = "b";
            var nodeA = space.CreateObject<DgNodeA>();
            nodeA.Name = "a";
            (nodeA.B, nodeB.A) = (nodeB, nodeA);

            space.CommitChanges();

            // A goes in without its optional reference; one update sets it once B exists.
            Assert.Equal(["insert DgNodeA", "insert DgNodeB", "update DgNodeA"], _log);
            Assert.Equal((1, 1), (nodeA.Version, nodeB.Version)); // as after a plain insert
            Assert.False(space.IsModified);
            (a, b) = (nodeA.Id, nodeB.Id);
        }

        using var check = Open(model);
        var loaded = check.GetObjectByKey<DgNodeA>(a)!;
        Assert.Equal(b, loaded.B!.Id);
        Assert.Same(loaded, loaded.B.A);
        Assert.Equal(1, loaded.Version);
        Assert.Equal(loaded.CreatedAt, loaded.ModifiedAt); // no modified stamp from the update
    }

    [ConformanceFact]
    public void ANewObjectThatRefersToAStoredOneNeedsNoUpdate()
    {
        var model = Model();
        using var space = Open(model);
        var nodeA = space.CreateObject<DgNodeA>();
        nodeA.Name = "a";
        var nodeB = space.CreateObject<DgNodeB>();
        (nodeB.Name, nodeB.A) = ("b", nodeA);
        space.CommitChanges();
        _log.Clear();

        var second = space.CreateObject<DgNodeA>();
        (second.Name, second.B) = ("a2", nodeB); // B is stored: an ordinary insert

        space.CommitChanges();
        Assert.Equal(["insert DgNodeA"], _log);
    }

    private SpoModel DeletedReferences() => new SpoModelBuilder().AddModule<DeletedReferenceModule>()
        .Build(CommitFaultProvider.Wrap(NewProvider(), onWrite: w => _log.Add(w.Split(':')[0])));

    private (Guid Target, Guid Referrer) SeedReference(SpoModel model)
    {
        using var space = Open(model);
        var target = space.CreateObject<DgTarget>();
        target.Name = "target";
        var referrer = space.CreateObject<DgReferrer>();
        (referrer.Number, referrer.First) = (1, target);
        space.CommitChanges();
        _log.Clear();
        return (target.Id, referrer.Id);
    }

    [ConformanceFact]
    public void AReferenceReadWhileItsTargetIsMarkedGivesTheTargetAgainAfterRollback()
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using var space = Open(model);
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        var target = space.GetObjectByKey<DgTarget>(targetId)!;
        space.Delete(target);

        Assert.Null(referrer.First);
        space.Rollback();

        Assert.Same(target, referrer.First);
        Assert.False(referrer.SpoHasChanges);
        referrer.Number = 2;
        space.CommitChanges();
        using var fresh = Open(model);
        Assert.Equal(targetId, fresh.GetObjectByKey<DgReferrer>(referrerId)!.First!.Id);
    }

    [ConformanceFact]
    public async Task AnIncludedReferenceToAMarkedTargetGivesTheTargetAgainAfterRollback()
    {
        var model = DeletedReferences();
        var (targetId, _) = SeedReference(model);
        using var space = Open(model);
        var target = space.GetObjectByKey<DgTarget>(targetId)!;
        space.Delete(target);

        var referrer = Assert.Single(await space.Query<DgReferrer>().Include(r => r.First).ToListAsync());
        Assert.Null(referrer.First);
        space.Rollback();

        Assert.Same(target, referrer.First);
    }

    [ConformanceFact]
    public void AReferenceSetToNothingByTheApplicationStaysNothingAfterRollbackOfAMarkedTarget()
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using var space = Open(model);
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        referrer.First = null;
        space.CommitChanges();
        var target = space.GetObjectByKey<DgTarget>(targetId)!;
        space.Delete(target);

        Assert.Null(referrer.First);
        space.Rollback();

        Assert.Null(referrer.First);
    }

    // A referrer whose reference was read for the first time while the target was marked for delete.
    private (ISpoObjectSpace Space, DgReferrer Referrer, DgTarget Target) ReadWhileMarked(SpoModel model)
    {
        var (targetId, referrerId) = SeedReference(model);
        var space = Open(model);
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        var target = space.GetObjectByKey<DgTarget>(targetId)!;
        space.Delete(target);
        Assert.Null(referrer.First);
        return (space, referrer, target);
    }

    [ConformanceTheory]
    [InlineData("Discard")]
    [InlineData("ReloadObject")]
    [InlineData("Refresh")]
    public void AReferenceReadWhileItsTargetIsMarkedGivesTheTargetAgainAfterTheMarkIsCleared(string how)
    {
        var model = DeletedReferences();
        var (space, referrer, target) = ReadWhileMarked(model);
        using var _ = space;
        var changed = new List<string?>();
        referrer.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        switch (how)
        {
            case "Discard": space.Discard(target); break;
            case "ReloadObject": space.ReloadObject(target); break;
            default: space.Refresh(); break;
        }

        Assert.Same(target, referrer.First);
        Assert.False(referrer.SpoHasChanges);
        if (how != "Refresh")
            Assert.Contains(nameof(DgReferrer.First), changed);
    }

    [ConformanceFact]
    public void AReferenceReadWhileItsTargetIsMarkedGivesTheTargetAgainAfterRestore()
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using (var earlier = Open(model))
        {
            earlier.Delete(earlier.GetObjectByKey<DgTarget>(targetId)!);
            earlier.CommitChanges();
        }
        using var space = Open(model);
        var target = space.Query<DgTarget>().IncludeDeleted().Single();
        space.Delete(target); // marked again: a delete of a deleted object is still a mark
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        Assert.Null(referrer.First);

        space.Restore(target);

        Assert.Same(target, referrer.First);
        Assert.False(referrer.SpoHasChanges);
    }

    [ConformanceFact]
    public void AReferenceToASoftDeletedTargetThatIsLoadedKeepsItOverRestore()
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using (var earlier = Open(model))
        {
            earlier.Delete(earlier.GetObjectByKey<DgTarget>(targetId)!);
            earlier.CommitChanges();
        }
        using var space = Open(model);
        var target = space.Query<DgTarget>().IncludeDeleted().Single();
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        Assert.Same(target, referrer.First);

        space.Restore(target);

        Assert.Same(target, referrer.First);
    }

    [ConformanceTheory]
    [InlineData("Discard")]
    [InlineData("Restore")]
    public void AReferenceSetToNothingByTheApplicationStaysNothingAfterTheMarkIsCleared(string how)
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using (var earlier = Open(model))
        {
            earlier.GetObjectByKey<DgReferrer>(referrerId)!.First = null;
            earlier.Delete(earlier.GetObjectByKey<DgTarget>(targetId)!);
            earlier.CommitChanges();
        }
        using var space = Open(model);
        var target = space.Query<DgTarget>().IncludeDeleted().Single();
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        space.Delete(target);
        Assert.Null(referrer.First);

        if (how == "Discard")
            space.Discard(target);
        else
            space.Restore(target);

        Assert.Null(referrer.First);
        Assert.False(referrer.SpoHasChanges);
    }

    [ConformanceTheory]
    [InlineData("Discard")]
    [InlineData("ReloadObject")]
    [InlineData("Refresh")]
    [InlineData("Rollback")]
    public void ANestedReferenceReadWhileItsTargetIsMarkedGivesTheTargetAgainAfterTheMarkIsCleared(string how)
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using var parent = Open(model);
        using var child = parent.CreateNestedObjectSpace();
        var referrer = child.GetObjectByKey<DgReferrer>(referrerId)!;
        var target = child.GetObjectByKey<DgTarget>(targetId)!;
        child.Delete(target);
        Assert.Null(referrer.First);

        switch (how)
        {
            case "Discard": child.Discard(target); break;
            case "ReloadObject": child.ReloadObject(target); break;
            case "Refresh": child.Refresh(); break;
            default: child.Rollback(); break;
        }

        Assert.Same(target, referrer.First);
    }

    [ConformanceFact]
    public void ALongLivedObjectSpaceDoesNotKeepADeletedTargetThatAQueryLeftOut()
    {
        var model = DeletedReferences();
        SeedReference(model);
        using var space = Open(model);
        var target = DeleteAfterAQueryLeftItOut(space);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(target.IsAlive);
        GC.KeepAlive(space);
    }

    // In a method of its own: no local of the test keeps the target alive.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference DeleteAfterAQueryLeftItOut(ISpoObjectSpace space)
    {
        space.Delete(space.Query<DgReferrer>().Single());
        var target = space.Query<DgTarget>().Single();
        space.Delete(target);
        Assert.Empty(space.Query<DgTarget>().ToList());
        space.CommitChanges();
        return new(target);
    }

    private static void RefusedDeletedNewTarget(Action commit, DgTarget target, Guid? referrer)
    {
        var refused = Assert.Throws<SpoReferencedObjectException>(commit);
        Assert.Equal("SPO1110", refused.Code);
        Assert.Equal(typeof(DgTarget).FullName, refused.Entity);
        if (referrer is { } id)
        {
            var referring = Assert.Single(refused.Referrers);
            Assert.Equal(id, Assert.Single(referring.Keys).ValueAt(0));
        }
    }

    [ConformanceFact]
    public async Task ANewObjectThatIsDeletedWhileAnotherRefersToItIsRefusedBeforeAnyStatement()
    {
        var model = DeletedReferences();
        using var space = Open(model);
        var target = space.CreateObject<DgTarget>();
        var referrer = space.CreateObject<DgReferrer>();
        (referrer.Number, referrer.First) = (1, target);
        space.Delete(target);

        RefusedDeletedNewTarget(() => space.CommitChanges(), target, referrer.Id);
        var refused = await Assert.ThrowsAsync<SpoReferencedObjectException>(() => space.CommitChangesAsync());
        Assert.Same(target, refused.Object);
        Assert.Empty(_log);
        Assert.True(space.IsNewObject(referrer));

        referrer.First = null;
        space.CommitChanges();
        using var fresh = Open(model);
        Assert.Null(fresh.GetObjectByKey<DgReferrer>(referrer.Id)!.First);
    }

    [ConformanceFact]
    public void AStoredObjectThatIsPointedAtADeletedNewObjectIsRefusedUntilItPointsElsewhere()
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using var space = Open(model);
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        var target = space.CreateObject<DgTarget>();
        referrer.First = target;
        space.Delete(target);

        RefusedDeletedNewTarget(() => space.CommitChanges(), target, referrerId);
        Assert.Empty(_log);

        referrer.First = space.GetObjectByKey<DgTarget>(targetId);
        space.CommitChanges();
    }

    [ConformanceFact]
    public void RollbackAfterARefusalGivesTheOldTargetAndTheNextCommitWorks()
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using var space = Open(model);
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        var target = space.CreateObject<DgTarget>();
        referrer.First = target;
        space.Delete(target);
        RefusedDeletedNewTarget(() => space.CommitChanges(), target, referrerId);

        space.Rollback();

        Assert.Equal(targetId, referrer.First!.Id);
        referrer.Number = 3;
        space.CommitChanges();
    }

    [ConformanceFact]
    public void ASoftDeletedReferrerThatPointsAtADeletedNewObjectIsRefused()
    {
        var model = DeletedReferences();
        var (_, referrerId) = SeedReference(model);
        using var space = Open(model);
        var referrer = space.GetObjectByKey<DgReferrer>(referrerId)!;
        var target = space.CreateObject<DgTarget>();
        referrer.First = target;
        space.Delete(target);
        space.Delete(referrer);

        RefusedDeletedNewTarget(() => space.CommitChanges(), target, referrerId);
        Assert.Empty(_log);
    }

    [ConformanceFact]
    public void AReferrerThatGoesWithTheCommitDoesNotKeepTheDeletedNewObject()
    {
        var model = DeletedReferences();
        using var space = Open(model);
        var target = space.CreateObject<DgTarget>();
        var referrer = space.CreateObject<DgReferrer>();
        referrer.First = target;
        space.Delete(target);
        space.Delete(referrer);

        space.CommitChanges();
    }

    [ConformanceFact]
    public void ARequiredReferenceToADeletedNewObjectIsRefused()
    {
        var model = DeletedReferences();
        using var space = Open(model);
        var a = space.CreateObject<DgNodeA>();
        var b = space.CreateObject<DgNodeB>();
        b.A = a;
        space.Delete(a);

        Assert.Equal(typeof(DgNodeA).FullName, Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges()).Entity);
        Assert.Empty(_log);
    }

    [ConformanceFact]
    public void AReferenceWithoutAForeignKeyDoesNotStoreTheKeyOfADeletedNewObject()
    {
        var model = DeletedReferences();
        using var space = Open(model);
        var target = space.CreateObject<DgTarget>();
        var loose = space.CreateObject<DgLoose>();
        loose.Target = target;
        space.Delete(target);

        Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges());
        Assert.Empty(_log);
    }

    [ConformanceFact]
    public void AManyToManyLinkToADeletedNewObjectGoesWithIt()
    {
        var model = DeletedReferences();
        using var space = Open(model);
        var label = space.CreateObject<DgLabel>();
        var target = space.CreateObject<DgTarget>();
        label.Targets.Add(target);
        space.Delete(target);

        space.CommitChanges();

        using var fresh = Open(model);
        Assert.Empty(fresh.Query<DgTarget>().ToList());
        Assert.Single(fresh.Query<DgLabel>().ToList());
    }

    [ConformanceFact]
    public void ANewObjectOfTheParentThatTheChildDeletesIsRefusedAtTheCommit()
    {
        var model = DeletedReferences();
        using var space = Open(model);
        var referrer = space.CreateObject<DgReferrer>();
        var target = space.CreateObject<DgTarget>();
        referrer.First = target;
        using var child = space.CreateNestedObjectSpace();
        child.Delete(child.GetObject(target));

        Assert.Throws<SpoReferencedObjectException>(() =>
        {
            child.CommitChanges();
            space.CommitChanges();
        });
        Assert.Empty(_log);
    }

    [ConformanceFact]
    public void ANewObjectOfTheChildThatIsDeletedThereDoesNotReachTheParent()
    {
        var model = DeletedReferences();
        using var space = Open(model);
        var referrer = space.CreateObject<DgReferrer>();
        using var child = space.CreateNestedObjectSpace();
        var childReferrer = child.GetObject(referrer);
        var childTarget = child.CreateObject<DgTarget>();
        childReferrer.First = childTarget;
        child.Delete(childTarget);

        Assert.Throws<SpoNestedConflictException>(() => child.CommitChanges());
        Assert.Null(referrer.First);
        childReferrer.First = null;
        child.CommitChanges();
        space.CommitChanges();
    }

    [ConformanceFact]
    public void AReferenceReadInAChildWhileItMarkedTheTargetGivesTheTargetAgainAfterItsRollback()
    {
        var model = DeletedReferences();
        var (targetId, referrerId) = SeedReference(model);
        using var space = Open(model);
        using var child = space.CreateNestedObjectSpace();
        var referrer = child.GetObject(space.GetObjectByKey<DgReferrer>(referrerId)!);
        var target = child.GetObject(space.GetObjectByKey<DgTarget>(targetId)!);
        child.Delete(target);
        var whileMarked = referrer.First;

        child.Rollback();

        Assert.Same(target, referrer.First);
        Assert.True(whileMarked is null || ReferenceEquals(whileMarked, target));
    }
}
