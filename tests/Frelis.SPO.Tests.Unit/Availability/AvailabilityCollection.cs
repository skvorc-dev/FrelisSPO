using Xunit;

namespace Frelis.SPO.Tests.Unit.Availability;

/// <summary>
/// The tests of the availability monitor run after the parallel tests, one at a time (card P1.F9.9). The monitor does its work on the
/// thread pool, which tests that block pool threads can hold up for seconds.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AvailabilityCollection
{
    /// <summary>The name the test classes give in <see cref="CollectionAttribute"/>.</summary>
    public const string Name = "Availability";
}
