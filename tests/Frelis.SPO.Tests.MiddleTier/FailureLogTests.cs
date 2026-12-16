using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

public sealed class FailureLogTests
{
    private const string PrivateMessage = "fixture-provider-value";

    [Fact]
    public void AProviderValueFailureKeepsItsStableCodeWithoutItsMessage()
    {
        var provider = WithStack(new OverflowException(PrivateMessage));
        var value = WithStack(SpoValueException.ProviderValueOutOfRange("fixture_table", provider));
        var wrapper = WithStack(new InvalidOperationException(PrivateMessage, value));

        Assert.Equal(SpoValueException.ProviderValueOutOfRangeCode, FailureLog.Code(wrapper));
        Assert.DoesNotContain(PrivateMessage, FailureLog.Types(wrapper), StringComparison.Ordinal);
        Assert.DoesNotContain(PrivateMessage, FailureLog.Stack(wrapper), StringComparison.Ordinal);
    }

    [Fact]
    public void NestedAggregatesLogEveryBranchInOrderWithoutDuplicatingTheFirstChild()
    {
        var first = WithStack(new FormatException(PrivateMessage));
        var last = WithStack(new IOException(PrivateMessage));
        var coded = WithStack(new SpoObjectSpaceException(SpoObjectSpaceException.Discarded, PrivateMessage));
        var inner = WithStack(new AggregateException(PrivateMessage, coded, last));
        var aggregate = WithStack(new AggregateException(PrivateMessage, first, inner));
        var wrapper = WithStack(new InvalidOperationException(PrivateMessage, aggregate));
        Exception[] ordered = [wrapper, aggregate, first, inner, coded, last];

        Assert.Equal(string.Join(" > ", ordered.Select(exception => exception.GetType().FullName)), FailureLog.Types(wrapper));
        Assert.Equal(SpoObjectSpaceException.Discarded, FailureLog.Code(wrapper));
        var stack = FailureLog.Stack(wrapper);
        Assert.Equal(string.Join(Environment.NewLine + "--- inner ---" + Environment.NewLine,
            ordered.Select(exception => exception.StackTrace)), stack);
        Assert.DoesNotContain(PrivateMessage, stack, StringComparison.Ordinal);
    }

    private static Exception WithStack(Exception exception)
    {
        Action fail = () => throw exception;
        return Assert.ThrowsAny<Exception>(fail);
    }
}
