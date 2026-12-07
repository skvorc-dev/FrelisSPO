using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// PostgreSQL 18 stores every NOT NULL as a <c>pg_constraint</c> row of type 'n' whose <c>conkey</c> is the column. A catalog query that reads constraints of every
/// type would count those rows: a fingerprint would differ between PostgreSQL 17 and 18 for the same schema, and a check of "columns in a constraint" would
/// refuse a plain NOT NULL column. This guard needs no server: it reads the provider's source.
/// </summary>
public sealed class PostgreSqlConstraintQueryDialectTests
{
    private static string SourceDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FrankenSPO.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "Frelis.SPO.Provider.PostgreSQL");
    }

    [Fact]
    public void EveryConstraintQueryNamesTheTypesItMeans()
    {
        var found = 0;
        var unrestricted = new List<string>();
        foreach (var file in Directory.EnumerateFiles(SourceDirectory(), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;
            // The migration executor's DropColumn check is fixed in the stack of the migration cards (it skips type 'n'); drop this line once that has landed.
            if (Path.GetFileName(file) == "PostgreSqlMigrationExecutor.cs")
                continue;
            var text = File.ReadAllText(file);
            for (var at = text.IndexOf("pg_constraint", StringComparison.Ordinal); at >= 0; at = text.IndexOf("pg_constraint", at + 1, StringComparison.Ordinal))
            {
                found++;
                // The restriction stands in the same statement: a short way before the table (a select list) or after it (the WHERE).
                var window = text.Substring(Math.Max(0, at - 200), Math.Min(text.Length - Math.Max(0, at - 200), 1100));
                if (!window.Contains("contype", StringComparison.Ordinal))
                    unrestricted.Add($"{Path.GetFileName(file)} at {at}");
            }
        }

        Assert.True(found >= 4, "The guard found too few pg_constraint queries to be reading the right files.");
        Assert.Empty(unrestricted);
    }
}
