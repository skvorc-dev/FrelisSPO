using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class DatabaseValueTests(SqliteFixture fixture) : Conformance.DatabaseValueTests(fixture), IClassFixture<SqliteFixture>
{
    protected override string GeneratedKeyColumn => "INTEGER PRIMARY KEY AUTOINCREMENT";

    protected override IReadOnlyList<string> ItemDdl =>
    [
        "CREATE TABLE \"DvItem\" (\"Id\" BLOB NOT NULL, \"Name\" TEXT NOT NULL, \"Number\" INTEGER NOT NULL, \"Stamp\" TEXT DEFAULT 'fresh', " +
            "\"Doubled\" INTEGER GENERATED ALWAYS AS (\"Number\" * 2) STORED, \"Touched\" INTEGER NOT NULL DEFAULT 1, PRIMARY KEY (\"Id\"))",
        "CREATE TRIGGER \"dv_inserted\" AFTER INSERT ON \"DvItem\" BEGIN UPDATE \"DvItem\" SET \"Touched\" = new.\"Number\" + 100 WHERE \"Id\" = new.\"Id\"; END",
        "CREATE TRIGGER \"dv_updated\" AFTER UPDATE OF \"Name\", \"Number\" ON \"DvItem\" BEGIN UPDATE \"DvItem\" SET \"Touched\" = old.\"Touched\" + 1 WHERE \"Id\" = new.\"Id\"; END",
    ];
}
