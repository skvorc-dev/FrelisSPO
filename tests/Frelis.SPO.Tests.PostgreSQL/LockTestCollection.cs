using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// The collection of the test classes that make transactions wait for each other on purpose: locks held for seconds, lock waits
/// that run out, deadlocks the server must find and break. xUnit runs a collection with parallelization disabled on its own, after
/// the classes that run in parallel, so these tests neither slow down nor disturb the others, and nothing else disturbs their timing.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LockTestCollection
{
    public const string Name = "Row locks (not parallel)";
}
