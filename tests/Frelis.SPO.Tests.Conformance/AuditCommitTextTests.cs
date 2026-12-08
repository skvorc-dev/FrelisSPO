using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("5c0a8e12-9d4b-4f7a-b1c3-000000002647")]
public sealed partial class AtNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext save)
    {
        if (Name == "stamped by the hook")
            save.Space.AuditReason = "the hook's reason";
        if (Name == "refused")
            save.Reject("AT01", "Not this name.");
    }
}

public sealed class AuditCommitTextModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AtNote.SpoMetadata];
}

/// <summary>The reason and correlation id an application gives its commits, local and through a middle-tier client (card P1.F26.47).</summary>
public abstract class AuditCommitTextTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool _remote = fixture.IsRemote;

    private ISpoObjectSpace Open() =>
        Open(new SpoModelBuilder().AddModule<AuditCommitTextModule>().UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Build(NewProvider()));

    // The reason and correlation id of the entries of one object, oldest first, read from the table itself. Ordered by the object's version, which
    // each commit raises: neither the clock nor an entry's id orders two commits of the same millisecond, and without seals there is no sequence.
    private List<(string? Reason, string? Correlation)> Entries(Guid id) =>
        [.. Db.Rows($"SELECT \"{AuditTables.Reason}\", \"{AuditTables.CorrelationId}\" FROM \"{AuditTables.AuditName}\" " +
                $"WHERE \"{AuditTables.EntityKey}\" = '{id:D}' ORDER BY \"{AuditTables.RowVersion}\"")
            .Select(static row => (row[0] as string, row[1] as string))];

    [ConformanceFact]
    public void ASuccessfulCommitWritesTheValuesAndClearsThem()
    {
        using var space = Open();
        var note = space.CreateObject<AtNote>();
        note.Name = "one";
        space.AuditReason = "first reason";
        space.AuditCorrelationId = "trace-1";
        space.CommitChanges();
        Assert.Equal((null, null), (space.AuditReason, space.AuditCorrelationId));
        note.Name = "two";
        space.CommitChanges();
        note.Name = "three";
        space.AuditReason = "third reason; DROP TABLE \"spo_audit\"; --";
        space.CommitChanges();

        Assert.Equal([("first reason", "trace-1"), (null, null), ("third reason; DROP TABLE \"spo_audit\"; --", null)], Entries(note.Id));
    }

    [ConformanceFact]
    public async Task AFailedCommitKeepsTheValuesForTheRetry()
    {
        using var space = Open();
        var note = space.CreateObject<AtNote>();
        note.Name = "refused";
        space.AuditReason = "import";
        space.AuditCorrelationId = "run-7";

        await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());
        Assert.Equal(("import", "run-7"), (space.AuditReason, space.AuditCorrelationId));
        note.Name = "accepted";
        await space.CommitChangesAsync();

        Assert.Equal([("import", "run-7")], Entries(note.Id));
        Assert.Null(space.AuditReason);
    }

    [ConformanceFact]
    public void ACommitWithNothingToWriteAndARollbackClearThem()
    {
        using var space = Open();
        space.AuditReason = "nothing";
        space.CommitChanges();
        Assert.Null(space.AuditReason);

        space.CreateObject<AtNote>().Name = "dropped";
        space.AuditCorrelationId = "dropped";
        space.Rollback();
        Assert.Null(space.AuditCorrelationId);
    }

    [ConformanceFact]
    public void ABlockKeepsThemUntilItCommits()
    {
        if (_remote)
            return; // a transaction block runs on the server only
        using var space = Open();
        var note = space.CreateObject<AtNote>();
        note.Name = "in a block";
        space.AuditReason = "block reason";

        Assert.ThrowsAny<Exception>(() => space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges();
            Assert.Equal("block reason", space.AuditReason);
            throw new InvalidOperationException("the block fails");
        }));
        Assert.Equal("block reason", space.AuditReason);
        Assert.Empty(Entries(note.Id));
        space.ExecuteInTransaction(_ => space.CommitChanges());

        Assert.Null(space.AuditReason);
        Assert.Equal("block reason", Assert.Single(Entries(note.Id)).Reason);
    }

    [ConformanceFact]
    public void AValueOfANestedObjectSpaceIsNotCarriedUp()
    {
        if (_remote)
            return; // nested ObjectSpaces of a client are covered by the nested suites
        using var space = Open();
        Guid id;
        using (var child = space.CreateNestedObjectSpace())
        {
            var note = child.CreateObject<AtNote>();
            note.Name = "from the child";
            id = note.Id;
            child.AuditReason = "the child's";
            child.CommitChanges();
        }
        Assert.Null(space.AuditReason);
        space.CommitChanges();

        Assert.Null(Assert.Single(Entries(id)).Reason);
    }

    [ConformanceFact]
    public async Task TheLongestValuesAreStoredAsGiven()
    {
        using var space = Open();
        var note = space.CreateObject<AtNote>();
        note.Name = "long";
        var reason = new string('r', 998) + "\U0001F642";
        var correlation = new string('c', 200);
        space.AuditReason = reason;
        space.AuditCorrelationId = correlation;
        await space.CommitChangesAsync();

        Assert.Equal([(reason, correlation)], Entries(note.Id));
    }

    [ConformanceTheory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    [InlineData("a\u0085b")]
    [InlineData("a\u001Bb")]
    public void AValueThatIsNotPlainTextIsRefusedAndNotSet(string value)
    {
        using var space = Open();
        space.AuditReason = "kept";
        space.AuditCorrelationId = "kept-too";

        Assert.Equal(SpoObjectSpaceException.AuditTextInvalid, Assert.Throws<SpoObjectSpaceException>(() => space.AuditReason = value).Code);
        Assert.Equal(SpoObjectSpaceException.AuditTextInvalid, Assert.Throws<SpoObjectSpaceException>(() => space.AuditCorrelationId = value).Code);
        Assert.Equal(("kept", "kept-too"), (space.AuditReason, space.AuditCorrelationId));
    }

    [ConformanceFact]
    public void TooLongAndUnpairedSurrogatesAreRefused()
    {
        using var space = Open();

        foreach (var value in new[] { new string('x', 1001), "a" + '\uD800' + "b", "\uDC00" })
            Assert.Throws<SpoObjectSpaceException>(() => space.AuditReason = value);
        Assert.Throws<SpoObjectSpaceException>(() => space.AuditCorrelationId = new string('x', 201));
        Assert.Null(space.AuditReason);
        Assert.Null(space.AuditCorrelationId);
    }

    [ConformanceFact]
    public void AHookThatSetsAReasonDuringTheCommitOverridesTheOneGiven()
    {
        using var space = Open();
        var note = space.CreateObject<AtNote>();
        note.Name = "stamped by the hook";
        space.AuditReason = "the caller's reason";
        space.CommitChanges();

        Assert.Equal("the hook's reason", Assert.Single(Entries(note.Id)).Reason);
    }
}
