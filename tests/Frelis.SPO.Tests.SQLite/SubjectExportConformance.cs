using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SubjectExportTests(SqliteFixture fixture) : Conformance.SubjectExportTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SubjectExportExtensionTests(SqliteFixture fixture) : Conformance.SubjectExportExtensionTests(fixture), IClassFixture<SqliteFixture>
{
    [Fact]
    public void StreamsFiftyMiBWithinAFixedAllocationBudget() => CheckLargeExportMemory();
}
