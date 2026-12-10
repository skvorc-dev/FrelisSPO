using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class ExistingViewTests(PostgreSqlFixture fixture)
    : Conformance.ExistingViewTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override string GuidType => "uuid";

    protected override bool SupportsNamedViews => true;
}
