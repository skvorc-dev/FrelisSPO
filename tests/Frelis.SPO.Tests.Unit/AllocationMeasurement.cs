namespace Frelis.SPO.Tests.Unit;

internal static class AllocationMeasurement
{
    public const int Rounds = 5;

    // A recurring allocation appears in every round. A one-time allocation from the runtime on this thread is not the cost of the operation.
    public static long Least(Action<int> work)
    {
        var least = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            work(round);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }
}
