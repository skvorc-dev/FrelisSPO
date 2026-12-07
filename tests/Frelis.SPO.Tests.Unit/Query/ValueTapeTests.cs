using System.Linq.Expressions;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public sealed class ValueTapeTests
{
    private sealed class Holder
    {
        public int Reads;

        public int Value
        {
            get
            {
                Reads++;
                return 7;
            }
        }

        public int Throws => throw new InvalidOperationException("captured code failed");

        public int CountsThenFails
        {
            get
            {
                Reads++;
                return ((string?)null)!.Length; // a null dereference after a side effect
            }
        }
    }

    private static Expression Capture(Holder holder, string member) => Expression.Property(Expression.Constant(holder), member);

    [Fact]
    public void AValueTheScanReadIsTakenFromTheTapeAndEvaluatedOnce()
    {
        var holder = new Holder();
        var node = Capture(holder, nameof(Holder.Value));
        var tape = new ValueTape();

        Assert.True(tape.TryScan(node, out var scanned));
        Assert.Equal(7, ValueTape.Read(tape, node));
        Assert.Equal(7, ValueTape.Read(tape, node)); // read again: still the same evaluation

        Assert.Equal(7, scanned);
        Assert.Equal(1, holder.Reads);
        Assert.False(tape.Unscanned);
        Assert.False(tape.Unread);
    }

    [Fact]
    public void AValueTheScanDidNotReadMakesTheTapeUnscanned()
    {
        var holder = new Holder();
        var tape = new ValueTape();
        Assert.True(tape.TryScan(Capture(holder, nameof(Holder.Value)), out _));

        Assert.Equal(7, ValueTape.Read(tape, Capture(holder, nameof(Holder.Value)))); // another node: not on the tape, evaluated

        Assert.True(tape.Unscanned);
        Assert.Equal(2, holder.Reads);
        Assert.True(tape.Unread); // and the scanned node was never read by the translator
    }

    [Fact]
    public void AValueTheTranslatorNeverReadMakesTheTapeUnread()
    {
        var holder = new Holder();
        var tape = new ValueTape();
        var first = Capture(holder, nameof(Holder.Value));
        Assert.True(tape.TryScan(first, out _));
        Assert.True(tape.TryScan(Capture(holder, nameof(Holder.Value)), out _));
        _ = ValueTape.Read(tape, first);

        Assert.True(tape.Unread);
        Assert.False(tape.Unscanned);
    }

    [Fact]
    public void AnEvaluationThatThrowsInTheScanPoisonsTheTapeAndTheTranslatorMeetsTheSameException()
    {
        var holder = new Holder();
        var node = Capture(holder, nameof(Holder.Throws));
        var tape = new ValueTape();

        Assert.False(tape.TryScan(node, out _));

        Assert.True(tape.Poisoned);
        Assert.Same(tape, tape.ForTranslator); // the translator still reads through the tape, so nothing runs twice
        Assert.Throws<InvalidOperationException>(() => ValueTape.Read(tape.ForTranslator, node));
    }

    [Fact]
    public void AGetterThatCountsAndThenFailsRunsOnceAndTheTranslatorMeetsTheSameNullDereference()
    {
        var holder = new Holder();
        var node = Capture(holder, nameof(Holder.CountsThenFails));
        var tape = new ValueTape();

        Assert.False(tape.TryScan(node, out _));
        var failure = Assert.Throws<NullReferenceException>(() => ValueTape.Read(tape.ForTranslator, node));

        Assert.Equal(1, holder.Reads); // the translator did not evaluate the operand again
        Assert.True(tape.Poisoned); // and the shape is not cached
        Assert.NotNull(failure);
    }

    [Fact]
    public void WithoutATapeAValueIsJustEvaluated()
    {
        var holder = new Holder();
        var node = Capture(holder, nameof(Holder.Value));

        Assert.Equal(7, ValueTape.Read(null, node));
        Assert.Equal(7, ValueTape.Read(null, node));
        Assert.Equal(2, holder.Reads);
    }

    [Fact]
    public void ATapeWithMoreValuesThanItTracksIsNeverCacheable()
    {
        var tape = new ValueTape();
        var nodes = Enumerable.Range(0, 70).Select(i => (Expression)Expression.Constant(i)).ToList();
        foreach (var node in nodes)
            Assert.True(tape.TryScan(node, out _));
        foreach (var node in nodes)
            _ = ValueTape.Read(tape, node);

        Assert.True(tape.Unread);
    }
}
