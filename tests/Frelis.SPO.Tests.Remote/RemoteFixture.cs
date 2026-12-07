using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// Runs the shared conformance suites in remote mode (card P1.F26.12a): every ObjectSpace a suite opens is a middle-tier client's, served by an
/// in-process test server over the real database of <paramref name="inner"/>; raw statements of the suite still reach that database directly.
/// </summary>
/// <param name="inner">The provider's own fixture, which makes the real databases.</param>
/// <param name="providerHoldsConnection">
/// True where the provider a suite builds its model with carries the database itself (PostgreSQL, SQL Server: <c>model.OpenObjectSpace()</c>); false
/// where the database's connection string names it at each open (SQLite).
/// </param>
/// <remarks>
/// A provider's test project derives one fixture with a parameterless constructor and one class per suite, in a namespace of its own, as for the
/// local run. What a remote ObjectSpace refuses is skipped by name through <see cref="KnownFailures"/>, never silently.
/// </remarks>
public abstract class RemoteFixture(ProviderFixture inner, bool providerHoldsConnection) : ProviderFixture
{
    /// <inheritdoc/>
    public override bool IsRemote => true;

    /// <summary>The tests skipped in remote mode, each with the refusal or limitation that skips it (see <see cref="RemoteKnownFailures"/>).</summary>
    public static IReadOnlyDictionary<string, string> KnownFailures => RemoteKnownFailures.All;

    /// <inheritdoc />
    public override ProviderDatabase CreateDatabase() => new RemoteDatabase(inner.CreateDatabase(), providerHoldsConnection);

    /// <inheritdoc />
    public override ProviderDatabase CreateSecondDatabase(ProviderDatabase first) =>
        new RemoteDatabase(inner.CreateSecondDatabase(first is RemoteDatabase remote ? remote.Inner : first), providerHoldsConnection);
}
