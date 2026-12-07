using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The rules of an assigned number (card P1.F8.3b, D-87): the number and its series fields are frozen, a failed commit or a
/// rolled-back block takes the number off the object again and leaves no gap, and a hard delete leaves its number unused.
/// </summary>
public abstract class SequentialRuleTests : ConformanceTests
{
    protected SequentialRuleTests(ProviderFixture fixture) : base(fixture) => SaInvoice.Server = null;

    private SpoModel Model() => new SpoModelBuilder().AddModule<SequentialModule>().Build(NewProvider());

    private static SaInvoice Invoice(ISpoObjectSpace space, string device = "DEV1", int year = 2026, int status = 2, SaKind kind = SaKind.Sale)
    {
        var invoice = space.CreateObject<SaInvoice>();
        (invoice.DeviceCode, invoice.Year, invoice.Status, invoice.Kind) = (device, year, status, kind);
        return invoice;
    }

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture);

    private long NextNumber() => Scalar("SELECT \"next_value\" FROM \"spo_sequence\" WHERE \"field_no\" = 4");

    private long Rows() => Scalar("SELECT count(*) FROM \"SaInvoice\"");

    // One saved invoice with the numbers 1 (Number), 1 (Ticket) and 1 (Slip); the counters stand at 2.
    private static SaInvoice SaveFirst(ISpoObjectSpace space)
    {
        var first = Invoice(space);
        space.CommitChanges();
        Assert.Equal((1L, 1, 1L), (first.Number, first.Ticket, first.Slip));
        return first;
    }

    private static void AssertUnassigned(SaInvoice invoice)
    {
        Assert.Equal(0L, invoice.Number);
        Assert.Null(invoice.Ticket);
        Assert.Null(invoice.Slip);
    }

    [ConformanceFact]
    public void ARejectingServerHookTakesTheNumberOffAndTheNextCommitGetsIt()
    {
        var model = Model();
        using var space = Open(model);
        SaveFirst(space);

        long seen = 0;
        SaInvoice.Server = (invoice, save) =>
        {
            seen = invoice.Number;
            save.Reject("NO", "Not today.");
        };
        var second = Invoice(space);
        var changes = new List<string?>();
        second.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.Throws<SpoCommitRejectedException>(() => space.CommitChanges());

        // The hook saw the number; the counter went back with the transaction and the object is unnumbered again, with a notification.
        Assert.Equal(2L, seen);
        AssertUnassigned(second);
        Assert.Equal(2, changes.Count(name => name == nameof(SaInvoice.Number)));
        Assert.Equal(2L, NextNumber());
        Assert.Equal(1L, Rows());

        SaInvoice.Server = null;
        space.CommitChanges();
        Assert.Equal((2L, 2, 2L), (second.Number, second.Ticket, second.Slip));
    }

    [ConformanceFact]
    public void AConstraintThatFailsTheCommitTakesTheNumberOffAndLeavesNoGap()
    {
        var model = Model();
        Guid key;
        using (var space = Open(model))
            key = SaveFirst(space).Id;

        using (var space = Open(model))
        {
            // The same Id once more: the insert fails behind the assignment.
            var twin = space.CreateObject<SaInvoice>(key);
            (twin.DeviceCode, twin.Year, twin.Status) = ("DEV1", 2026, 2);
            Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
            AssertUnassigned(twin);
        }
        Assert.Equal(2L, NextNumber());

        using var next = Open(model);
        var second = Invoice(next);
        next.CommitChanges();
        Assert.Equal((2L, 2, 2L), (second.Number, second.Ticket, second.Slip));
    }

    [ConformanceFact]
    public async Task ACancelledCommitTakesTheNumberOffAndARetryAssignsAgain()
    {
        Db.ServerSharesTheTestFlow = true; // in remote mode the server's copies of the hooks run under this test's script
        var model = Model();
        using var space = Open(model);
        SaveFirst(space);

        using var cancel = new CancellationTokenSource();
        SaInvoice.Server = (_, _) => cancel.Cancel();
        var second = Invoice(space, status: 1);
        await space.CommitChangesAsync(); // the server hook runs for it from now on; nothing to cancel yet
        Assert.Equal(0L, second.Number);

        // A loaded object whose condition turns true: the number comes with an UPDATE, and goes when that commit is cancelled.
        using var cancelled = new CancellationTokenSource();
        SaInvoice.Server = (_, _) => cancelled.Cancel();
        second.Status = 2;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync(cancelled.Token));
        Assert.Equal(0L, second.Number);
        Assert.Equal(2L, NextNumber());
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"SaInvoice\" WHERE \"Number\" = 2"));

        SaInvoice.Server = null;
        await space.CommitChangesAsync();
        Assert.Equal(2L, second.Number);
        Assert.Equal(1L, Scalar("SELECT count(*) FROM \"SaInvoice\" WHERE \"Number\" = 2"));
    }

    [ConformanceFact]
    public void AnAssignedNumberNeverChangesAndSettingItBackIsNoChange()
    {
        var model = Model();
        using var space = Open(model);
        var first = SaveFirst(space);

        first.Number = 5;
        first.Formatted = "changed";
        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
        Assert.Equal("SPO1124", error.Code);
        Assert.Equal(SpoObjectSpaceException.SequentialNumberChanged, error.Code);
        Assert.Equal((SpoKeyValue)first.Id, error.Key);
        Assert.Contains("SaInvoice", error.Message, StringComparison.Ordinal);
        Assert.Contains("Number", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("5", error.Message, StringComparison.Ordinal);
        // Nothing was written.
        Assert.Equal("", Db.Scalar("SELECT \"Formatted\" FROM \"SaInvoice\""));

        // Back to what it was: not a write.
        first.Number = 1;
        space.CommitChanges();
        Assert.Equal("changed", Db.Scalar("SELECT \"Formatted\" FROM \"SaInvoice\""));
        Assert.Equal(1L, Scalar("SELECT \"Number\" FROM \"SaInvoice\""));

        // The nullable number is the same: taking it away is a change.
        first.Ticket = null;
        Assert.Equal("SPO1124", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        first.Ticket = 1;
        space.CommitChanges();
    }

    [ConformanceFact]
    public void ATypedInNumberIsRefusedOnANewAndOnAStoredObject()
    {
        var model = Model();
        using var space = Open(model);
        var draft = Invoice(space, status: 1);
        space.CommitChanges();
        Assert.Equal(0L, draft.Number);

        // A stored object without a number: only the save gives it one.
        draft.Number = 9;
        Assert.Equal("SPO1124", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        draft.Number = 0;
        space.CommitChanges();

        // A new object.
        var typed = Invoice(space);
        typed.Number = 9;
        Assert.Equal("SPO1124", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        Assert.Equal(1L, Rows());
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"spo_sequence\" WHERE \"field_no\" = 4"));

        typed.Number = 0;
        space.CommitChanges();
        Assert.Equal(1L, typed.Number);
    }

    [ConformanceFact]
    public void ASeriesFieldIsFrozenOnceTheNumberIsAssigned()
    {
        var model = Model();
        using var space = Open(model);
        var invoice = Invoice(space, "DEV1", 2025, status: 1);
        space.CommitChanges();

        // No number yet: the series fields of Number are free. (Slip was assigned at the insert, so its series field is not.)
        invoice.Year = 2026;
        invoice.DeviceCode = "DEV2";
        space.CommitChanges();
        invoice.Kind = SaKind.Credit;
        var kind = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
        Assert.Equal("SPO1125", kind.Code);
        Assert.Contains("Kind", kind.Message, StringComparison.Ordinal);
        Assert.Contains("Slip", kind.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Credit", kind.Message, StringComparison.Ordinal);
        invoice.Kind = SaKind.Sale;

        // The commit that assigns the number may still set the series: it is read when the number is taken.
        (invoice.Status, invoice.Year) = (2, 2027);
        space.CommitChanges();
        Assert.Equal((1L, 2027), (invoice.Number, invoice.Year));

        invoice.Year = 2028;
        var year = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
        Assert.Equal(SpoObjectSpaceException.SequentialSeriesChanged, year.Code);
        Assert.Equal((SpoKeyValue)invoice.Id, year.Key);
        Assert.Contains("Year", year.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("2028", year.Message, StringComparison.Ordinal);
        Assert.Equal(2027L, Scalar("SELECT \"Year\" FROM \"SaInvoice\""));

        invoice.Year = 2027;
        invoice.Formatted = "ok";
        space.CommitChanges();
        Assert.Equal("ok", Db.Scalar("SELECT \"Formatted\" FROM \"SaInvoice\""));
    }

    [ConformanceFact]
    public void AServerHookReadsTheNumberButCannotChangeItOrItsSeries()
    {
        var model = Model();
        using var space = Open(model);

        SaInvoice.Server = (invoice, _) => invoice.Number += 10;
        var first = Invoice(space);
        Assert.Equal("SPO1124", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        Assert.Equal(0L, first.Number);

        SaInvoice.Server = (invoice, _) => invoice.Year = 1999;
        Assert.Equal("SPO1125", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        Assert.Equal(0L, Rows());
        Assert.Equal(0L, Scalar("SELECT count(*) FROM \"spo_sequence\""));

        SaInvoice.Server = null;
        first.Year = 2026;
        space.CommitChanges();
        Assert.Equal(1L, first.Number);
    }

    [ConformanceFact]
    public void InsideABlockTheNumberShowsAndAnOuterRollbackTakesItOffWithoutAGap()
    {
        var model = Model();
        using var space = Open(model);
        SaveFirst(space);

        var second = Invoice(space);
        var draft = Invoice(space, status: 1);
        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges();
            // Visible behind the inner commit, and frozen like any assigned number.
            Assert.Equal((2L, 2, 2L), (second.Number, second.Ticket, second.Slip));
            Assert.Equal((0L, 3), (draft.Number, draft.Ticket));
            draft.Status = 2;
            space.CommitChanges();
            Assert.Equal(3L, draft.Number);
            throw new InvalidOperationException("the block fails");
        }));

        AssertUnassigned(second);
        AssertUnassigned(draft);
        Assert.Equal(2L, NextNumber());
        Assert.Equal(1L, Rows());

        // The retry assigns again, the same numbers.
        space.ExecuteInTransaction(_ => space.CommitChanges());
        Assert.Equal((2L, 2, 2L), (second.Number, second.Ticket, second.Slip));
        Assert.Equal((3L, 3, 3L), (draft.Number, draft.Ticket, draft.Slip));
        Assert.Equal(4L, NextNumber());
        // Committed for good: the rules hold as after any commit.
        second.Number = 7;
        Assert.Equal("SPO1124", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
    }

    [ConformanceFact]
    public void AHardDeleteLeavesItsNumberUnused()
    {
        var model = Model();
        using var space = Open(model);
        SaveFirst(space);
        var second = Invoice(space);
        space.CommitChanges();

        space.Delete(second);
        space.Purge(second);
        space.CommitChanges();
        Assert.Equal(1L, Rows());

        // The counter never steps back: 2 stays unused.
        var third = Invoice(space);
        space.CommitChanges();
        Assert.Equal(3L, third.Number);
    }
}
