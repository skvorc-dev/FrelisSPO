using System.Runtime.CompilerServices;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F6.A10: an ObjectSpace reads its identity map and new-object list through shared empty instances. A direct write to one would
// corrupt every ObjectSpace in the process, so after the whole assembly ran (all conformance suites, local and Remote) the run fails
// when one of them is not empty any more. Release builds pay nothing per ObjectSpace; this runs once at process exit.
internal static class SharedEmptyStateGuard
{
    [ModuleInitializer]
    internal static void Register() => AppDomain.CurrentDomain.ProcessExit += static (_, _) =>
    {
        if (SpoObjectSpace.SharedEmptiesAreEmpty)
            return;
        Console.Error.WriteLine("A write reached the shared empty identity map or new-object list of SpoObjectSpace (P1.F6.A10).");
        Environment.ExitCode = 1;
    };
}
