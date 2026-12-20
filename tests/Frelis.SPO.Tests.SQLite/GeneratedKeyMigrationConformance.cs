using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class GeneratedKeyMigrationTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.Conformance.GeneratedKeyMigrationTests(fixture), IClassFixture<SqliteFixture>;
