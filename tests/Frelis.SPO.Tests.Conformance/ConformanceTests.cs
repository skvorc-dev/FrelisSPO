using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Base of every conformance suite: a fresh database per test, removed afterwards.</summary>
public abstract class ConformanceTests : IDisposable
{
    protected ConformanceTests(ProviderFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        Db = fixture.CreateDatabase();
    }

    protected ProviderDatabase Db { get; }

    protected ISpoProvider NewProvider() => Db.CreateProvider();

    protected ISpoObjectSpace Open(SpoModel model) => Db.OpenObjectSpace(model);

    protected ISpoConnection OpenConnection(ISpoProvider? provider = null) => Db.OpenConnection(provider ?? NewProvider());

    /// <summary>
    /// Runs the schema check of the application-connection open once, on a connection without a transaction (card P1.F9.14). An open on the
    /// application's transaction afterwards reads no catalog (D-122). Inside a transaction SQL Server cannot repeat a catalog read it ended as a
    /// deadlock victim (1205), because it has rolled the whole transaction back, and other test classes run DDL in the same database meanwhile.
    /// </summary>
    protected void CheckSchemaOnApplicationConnection(SpoModel model)
    {
        using var app = Db.OpenApplicationConnection();
        using var space = app.OpenObjectSpace(model, inTransaction: false);
    }

    /// <summary>Expects the provider's "value cannot be stored or read exactly" failure and returns its code, table and column.</summary>
    protected ValueFailure ThrowsValueError(Action action) => Db.CaptureValueError(action);

    /// <summary>
    /// String keys that differ only by case, an accent or a trailing space. SQL Server ignores trailing spaces when it compares text,
    /// so a key that ends in a space is refused there (SPO1105, tested in the provider's own tests) and is left out.
    /// </summary>
    protected string[] OrdinalKeys() => NewProvider().Name == "SQL Server" ? ["a", "A", "á"] : ["a", "A", "á", "a "];

    /// <summary>PostgreSQL text cannot hold the null character (0x00), and the SQL Server provider refuses it by design; both raise SPO1026 at save.</summary>
    protected bool NulRefused => NewProvider().Name is "PostgreSQL" or "SQL Server";

    /// <summary>
    /// Whether a name made only of <c>a</c> is a legal length for this provider, so that the "too long" cases of the hostile-name suites (64 and 129
    /// characters, a prefix of 60 and of 125) apply only where the provider's limit is below them: PostgreSQL stops at 63, SQL Server at 128.
    /// <paramref name="otherPart"/> is the length of the name the value is joined with, as the table name is after a prefix.
    /// </summary>
    protected bool IsLegalLength(string name, int otherPart = 0) =>
        name.Length > 0 && name.All(c => c == 'a') && name.Length + otherPart <= NewProvider().MaxIdentifierLength;

    public void Dispose()
    {
        Db.Dispose();
        GC.SuppressFinalize(this);
    }
}
