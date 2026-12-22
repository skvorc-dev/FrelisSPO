using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// What a provider's test project supplies to run the conformance suite: one fixture per test class, one fresh database per test.
/// </summary>
/// <remarks>
/// Decorate the fixture with <see cref="ConformanceProviderCapabilitiesAttribute"/> so discovery can select tests without opening a database.
/// A provider plugs in by deriving one concrete class per abstract suite and passing its fixture. Everything the suites need to know
/// about the provider sits behind this type and <see cref="ProviderDatabase"/>; the suites contain no provider types.
/// </remarks>
public abstract class ProviderFixture
{
    // Card P1.F6b.1: every statement the cache serves in the conformance suites is also rendered cold and compared, so a shape key that
    // misses an input fails in any test that happens to hit it.
    protected ProviderFixture() => SpoStatementCache.VerifyHits = true;

    /// <summary>Whether the suites run through the middle tier (card P1.F26.23): an assertion on a text the wire does not carry may then be relaxed.</summary>
    public virtual bool IsRemote => false;

    /// <summary>Creates an empty database for one test; disposing it removes the database.</summary>
    public abstract ProviderDatabase CreateDatabase();

    /// <summary>
    /// Creates an empty database that a model built for <paramref name="first"/> reaches as a second database, as another connection string
    /// would. The default is a new database; a provider whose model names where the tables are (a SQL Server schema) puts the second
    /// database at the same place of another database.
    /// </summary>
    public virtual ProviderDatabase CreateSecondDatabase(ProviderDatabase first) => CreateDatabase();
}
