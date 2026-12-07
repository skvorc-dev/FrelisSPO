using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class DatabaseKeyReferenceTests(SqliteFixture fixture) : Conformance.DatabaseKeyReferenceTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DatabaseKeyTests(SqliteFixture fixture) : Conformance.DatabaseKeyTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DatabaseKeySchemaTests(SqliteFixture fixture) : Conformance.DatabaseKeySchemaTests(fixture), IClassFixture<SqliteFixture>
{
    // Every rowid key: SQLite generates it with or without AUTOINCREMENT, and an older table rarely says NOT NULL.
    protected override IReadOnlyList<IReadOnlyList<string>> GeneratedForms =>
    [
        ["CREATE TABLE \"DkEntry\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"Name\" TEXT NOT NULL)"],
        ["CREATE TABLE \"DkEntry\" (\"Id\" INTEGER PRIMARY KEY, \"Name\" TEXT NOT NULL)"],
        ["CREATE TABLE \"DkEntry\" (\"Id\" integer not null primary key, \"Name\" TEXT NOT NULL)"],
        ["CREATE TABLE \"DkEntry\" (\"Id\" INTEGER, \"Name\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))"],
    ];

    // Keys that look alike and are no rowid: SQLite never fills them.
    protected override IReadOnlyList<IReadOnlyList<string>> NotGeneratedForms =>
    [
        ["CREATE TABLE \"DkEntry\" (\"Id\" INT NOT NULL PRIMARY KEY, \"Name\" TEXT NOT NULL)"],
        ["CREATE TABLE \"DkEntry\" (\"Id\" INTEGER NOT NULL PRIMARY KEY DESC, \"Name\" TEXT NOT NULL)"],
        ["CREATE TABLE \"DkEntry\" (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Name\" TEXT NOT NULL) WITHOUT ROWID"],
        ["CREATE TABLE \"DkEntry\" (\"Id\" INTEGER NOT NULL, \"Name\" TEXT NOT NULL, PRIMARY KEY (\"Id\", \"Name\"))"],
        ["CREATE TABLE \"DkEntry\" (\"Id\" INTEGER NOT NULL, \"Name\" TEXT NOT NULL)"],
    ];

    protected override IReadOnlyList<string> DropEntry => ["DROP TABLE \"DkEntry\""];
}
