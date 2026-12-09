using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Schema;

public sealed class AcceptedColumnTypesTests
{
    [Fact]
    public void TheDocumentedColumnTableMatchesTheCatalogRules()
    {
        var path = DocumentationPath();
        var documented = File.ReadLines(path)
            .Where(line => line.StartsWith("| SQLite | `", StringComparison.Ordinal)
                || line.StartsWith("| PostgreSQL | `", StringComparison.Ordinal)
                || line.StartsWith("| SQL Server | `", StringComparison.Ordinal))
            .ToArray();
        var expected = AcceptedColumnTypes.Rules.GroupBy(rule => (rule.Provider, rule.StorageType)).Select(group =>
        {
            var provider = group.Key.Provider == ExistingColumnProvider.SqlServer ? "SQL Server" : group.Key.Provider.ToString();
            var logical = group.Key.StorageType switch
            {
                SpoStorageType.Int32 => "int",
                SpoStorageType.Int64 => "long",
                SpoStorageType.Boolean => "bool",
                SpoStorageType.String => "string",
                SpoStorageType.Decimal => "decimal",
                _ => group.Key.StorageType.ToString(),
            };
            return $"| {provider} | `{logical}` | {string.Join(", ", group.Select(rule => $"`{rule.Label}`"))} |";
        });
        Assert.Equal(expected, documented);
    }

    private static string DocumentationPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "site", "existing-databases.md");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("The existing database guide could not be found.");
    }
}
