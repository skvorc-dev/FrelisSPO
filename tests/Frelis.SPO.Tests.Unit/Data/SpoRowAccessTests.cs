using Frelis.SPO.Abstractions.Data;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Data;

public sealed class SpoRowAccessTests
{
    private static object ReadKey(ISpoRowReader reader, out bool isDeleted)
    {
        isDeleted = false;
        return 0;
    }

    [Fact]
    public void EveryDelegateAndTheSlotsAreRequired()
    {
        Action<object, ISpoRowReader> read = static (_, _) => { };
        Action<object, ISpoRowWriter, bool> write = static (_, _, _) => { };

        Assert.Throws<ArgumentNullException>(() => new SpoRowAccess(null!, read, write, [0]));
        Assert.Throws<ArgumentNullException>(() => new SpoRowAccess(ReadKey, null!, write, [0]));
        Assert.Throws<ArgumentNullException>(() => new SpoRowAccess(ReadKey, read, null!, [0]));
        Assert.Throws<ArgumentNullException>(() => new SpoRowAccess(ReadKey, read, write, null!));
    }

    [Fact]
    public void TheSlotsAreCopied()
    {
        var slots = new[] { 0, 1, 2 };
        var access = new SpoRowAccess(ReadKey, static (_, _) => { }, static (_, _, _) => { }, slots);
        slots[1] = 9;

        Assert.Equal([0, 1, 2], access.Slots);
    }
}
