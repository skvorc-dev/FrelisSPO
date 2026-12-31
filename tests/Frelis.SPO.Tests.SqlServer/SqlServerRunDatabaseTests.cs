using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class SqlServerRunDatabaseTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    [ConformanceFact]
    public void AFullRunDatabaseStaysAvailableToExistingTestsAndIsDroppedWhenTheLastOneDisposes()
    {
        string? nextDatabase = null;
        string firstDatabase;
        using (var first = fixture.CreateDatabase())
        {
            firstDatabase = first.DatabaseName;
            for (var i = 0; i < 256; i++)
            {
                using var next = fixture.CreateDatabase();
                var name = next.DatabaseName;
                if (name != firstDatabase)
                {
                    nextDatabase = name;
                    break;
                }
            }

            Assert.NotNull(nextDatabase);
            Assert.Equal(1, first.Scalar("SELECT 1"));
        }

        Assert.False(SqlServerDatabase.Exists(firstDatabase));
        Assert.True(SqlServerDatabase.Exists(nextDatabase));
    }
}
