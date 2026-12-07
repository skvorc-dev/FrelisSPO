using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// The tests that subscribe a listener to FrankenSPO's spans or meters. Such a listener is process-wide: while it listens, every other
/// test's statements are measured, and its callbacks allocate on their threads. So these classes run one at a time, beside nothing
/// (cards P1.F23.2 and P1.F23.3).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessListenerCollection
{
    /// <summary>The name the test classes give in <see cref="CollectionAttribute"/>.</summary>
    public const string Name = "Process listeners";
}
