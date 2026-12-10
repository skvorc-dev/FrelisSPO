using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class ExistingViewTests(SqliteFixture fixture)
    : Conformance.ExistingViewTests(fixture), IClassFixture<SqliteFixture>
{
    protected override string GuidType => "BLOB";

    protected override bool SupportsNamedViews => false;
}
