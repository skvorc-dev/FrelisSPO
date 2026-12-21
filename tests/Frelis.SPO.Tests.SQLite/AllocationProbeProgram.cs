using System.Globalization;

namespace Frelis.SPO.Tests.SQLite;

// The test assembly is also executable under the test SDK. A fresh process makes the allocation probe independent
// of the tiering and dynamic profile of unrelated conformance tests.
internal static class AllocationProbeProgram
{
    internal const string GetByKey = "--measure-get-by-key-allocation";

    public static int Main(string[] args)
    {
        if (args is [GetByKey])
            Console.WriteLine(SweepRestAllocationTests.MeasureStoredRowAllocation().ToString(CultureInfo.InvariantCulture));
        return 0;
    }
}
