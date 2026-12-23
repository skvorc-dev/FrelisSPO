using System.Globalization;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// Server hooks, a failure inside the server's commit and <c>Cancel()</c> over the wire (card P1.F26.24b): what the conformance suites assert on
/// the client's own instances or with a local exception type, in the form a remote client gets it (docs/architecture/remote-access.md, the hook,
/// failure and cancellation rules of F26).
/// </summary>
/// <remarks>
/// The server shares the test's async flow (<see cref="ProviderDatabase.ServerSharesTheTestFlow"/>), so the hook script of the delete and server hook
/// suite steers and records the server's copies of the hooks. Derive it with the provider's <see cref="RemoteFixture"/>.
/// </remarks>
public abstract class RemoteServerHookTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static DhHooks Script => DhScript.Now;

    private SpoModel HookModel()
    {
        Db.ServerSharesTheTestFlow = true;
        var script = Script; // created in the test's own flow, before the first commit
        return new SpoModelBuilder().AddModule<DhModule>().Build(CommitFaultProvider.Wrap(NewProvider(), onBegin: () => script.Trace.Add("begin")));
    }

    private long Number(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void ABothHookRunsOnTheClientAndAgainOnTheServersCopyAndAServerHookOnlyThere()
    {
        var model = HookModel();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<DhDoc>().Number = "A";

        space.CommitChanges();

        Assert.Equal(["saving A", "saving A", "begin", "server A"], Script.Trace);
    }

    [ConformanceFact]
    public void AServerHooksChangeOfItsOwnObjectReachesTheClientsObjectWithoutAChangeBit()
    {
        var model = HookModel();
        using var space = model.OpenObjectSpace(Db);
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "A";
        Script.Server = (entity, save) =>
        {
            Assert.NotSame(doc, entity); // the server's copy
            ((DhDoc)entity).Note = "posted, new=" + save.IsNew;
        };

        space.CommitChanges();

        Assert.Equal("posted, new=True", doc.Note);
        Assert.False(space.IsModifiedObject(doc));
        Assert.Equal("posted, new=True", Db.Scalar("SELECT \"Note\" FROM \"DhDoc\""));
    }

    [ConformanceFact]
    public void AnExceptionFromAServerHookIsSpo1225RollsBackAndTheClientKeepsItsChanges()
    {
        var model = HookModel();
        using (var seed = model.OpenObjectSpace(Db))
        {
            var dhDoc = seed.CreateObject<DhDoc>();
            dhDoc.Number = "D-1";
            dhDoc.Total = 10;
            seed.CommitChanges();
        }
        using var space = model.OpenObjectSpace(Db);
        var doc = space.Query<DhDoc>().Single();
        doc.Total = 99;
        var item = space.CreateObject<DhItem>();
        item.Label = "new";
        Script.Server = (_, _) => throw new InvalidOperationException("the server rule failed");

        var error = Assert.Throws<SpoMiddleTierClientException>(space.CommitChanges);

        Assert.Equal("SPO1225", error.Code);
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DhItem\""));
        Assert.Equal(99, doc.Total);
        Assert.True(space.IsModifiedObject(doc));
        Assert.True(space.IsNewObject(item));

        Script.Server = null;
        space.CommitChanges();
        Assert.Equal(99L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(1L, Number("SELECT count(*) FROM \"DhItem\""));
    }

    // Card P1.F26.41: the remote form of DeleteAndServerHookTests.AServerHookThatCreatesAnObjectFailsClosedAndTheTrackingStateStays.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AServerHookThatCreatesAnObjectIsSpo1225OfSpo1085WritesNothingAndTheTrackingStateStays(bool async)
    {
        var model = HookModel();
        Guid docId;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var seeded = seed.CreateObject<DhDoc>();
            seeded.Number = "D-1";
            seeded.Total = 10;
            seed.CommitChanges();
            docId = seeded.Id;
        }
        await using var space = model.OpenObjectSpace(Db);
        var doc = space.GetObjectByKey<DhDoc>(docId)!;
        doc.Total = 20;
        var item = space.CreateObject<DhItem>();
        item.Label = "new";
        SpoObjectSpaceException? refused = null;
        Script.Server = (entity, save) =>
        {
            if (entity is not DhDoc)
                return;
            try
            {
                save.Space.CreateObject<DhItem>().Label = "made by the server";
            }
            catch (SpoObjectSpaceException ex)
            {
                refused = ex;
                throw;
            }
        };

        var error = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () =>
        {
            if (async)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
        });

        // The client gets the generic code only; the cause is the server's own refusal of the call.
        Assert.Equal("SPO1225", error.Code);
        Assert.Equal("SPO1085", refused?.Code);
        Assert.Equal(10L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(1L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DhItem\""));
        Assert.Equal([item, doc], space.ModifiedObjects);
        Assert.True(space.IsNewObject(item));
        Assert.False(space.IsNewObject(doc));
        Assert.Equal((20, 1L), (doc.Total, doc.Version));
        Assert.Equal(10, space.GetOriginalValue(doc, nameof(DhDoc.Total)));

        Script.Server = null;
        await space.CommitChangesAsync();
        Assert.Equal(20L, Number("SELECT \"Total\" FROM \"DhDoc\""));
        Assert.Equal(2L, Number("SELECT \"Version\" FROM \"DhDoc\""));
        Assert.Equal(1L, Number("SELECT count(*) FROM \"DhItem\""));
    }

    [ConformanceFact]
    public void AServerHooksRejectionArrivesWithoutItsCodeOrObjectAndTheRetryWritesEachRowOnce()
    {
        var model = HookModel();
        using var space = model.OpenObjectSpace(Db);
        var first = space.CreateObject<DhDoc>();
        first.Number = "A";
        space.CreateObject<DhDoc>().Number = "B";
        Script.Server = (entity, save) =>
        {
            if (entity is DhDoc { Number: "A" })
                save.Reject("PERIOD", "The period is closed.");
        };

        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        Assert.Equal(SpoCommitRejectedException.ErrorCode, error.Code);
        var rejection = Assert.Single(error.Rejections);
        Assert.Equal((SpoWireErrorReader.NotReported, string.Empty), (rejection.Code, rejection.Message));
        Assert.IsType<DhDoc>(rejection.Entity);
        Assert.NotSame(first, rejection.Entity);
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DhDoc\""));
        Assert.True(space.IsNewObject(first));

        Script.Server = null;
        space.CommitChanges();
        Assert.Equal(2L, Number("SELECT count(*) FROM \"DhDoc\""));
        Assert.Equal(2L, Number("SELECT sum(\"Version\") FROM \"DhDoc\""));
    }

    // A code of the fixed list arrives as the server's local commit has it; an application's code, or a listed look-alike, does not.
    [ConformanceTheory]
    [InlineData("SPO1307", "SPO1307")]
    [InlineData("SPO1309", "SPO1309")]
    [InlineData("SPO1310", SpoWireErrorReader.NotReported)]
    [InlineData("PERIOD-2026-17", SpoWireErrorReader.NotReported)]
    public void AServerHooksRejectionKeepsOnlyACodeOfTheFixedList(string code, string expected)
    {
        var model = HookModel();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<DhDoc>().Number = "A";
        Script.Server = (_, save) => save.Reject(code, "SECRET-TEXT", nameof(DhDoc.Number));

        var error = Assert.Throws<SpoCommitRejectedException>(space.CommitChanges);

        var rejection = Assert.Single(error.Rejections);
        Assert.Equal((expected, string.Empty, nameof(DhDoc.Number)), (rejection.Code, rejection.Message, rejection.PropertyName));
    }

    [ConformanceFact]
    public void ASyncClientCommitRunsTheAsyncFormOfAServerHook()
    {
        var model = HookModel();
        using var space = model.OpenObjectSpace(Db);
        space.CreateObject<DhAsyncServer>();
        space.CreateObject<DhBoth>();

        space.CommitChanges(); // locally SPO1082 for the async-only hook, and the sync form of the other

        Assert.Equal("async", Db.Scalar("SELECT \"Via\" FROM \"DhAsyncServer\""));
        Assert.Equal("async", Db.Scalar("SELECT \"Via\" FROM \"DhBoth\""));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelReachesACommitInFlightThatNothingElseCanCancel(bool async)
    {
        ISpoObjectSpace? target = null;
        var model = new SpoModelBuilder().AddModule<TransactionModule>()
            .Build(CommitFaultProvider.Wrap(NewProvider(), onWrite: _ => target?.Cancel()));
        await using var space = Db.OpenObjectSpace(model);
        var person = space.CreateObject<Person>();
        person.Name = "cancelled";
        person.Balance = 1m;
        person.Level = Tier.Basic;
        person.Joined = DateTimeOffset.UnixEpoch;
        target = space; // the server's insert cancels the client's call, which has no token, timeout or request-aborted token of its own

        if (async)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync());
        else
            Assert.ThrowsAny<OperationCanceledException>(space.CommitChanges);

        Assert.Equal(0L, Number("SELECT count(*) FROM \"Person\""));
        Assert.True(space.IsNewObject(person));
        Assert.Equal(0, ((SpoObjectSpace)space).LiveCancellationSources);

        target = null;
        await space.CommitChangesAsync();
        Assert.Equal(1L, Number("SELECT count(*) FROM \"Person\""));
    }
}
