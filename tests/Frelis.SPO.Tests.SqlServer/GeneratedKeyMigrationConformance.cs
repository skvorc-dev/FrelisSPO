using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class GeneratedKeyMigrationTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.Conformance.GeneratedKeyMigrationTests(fixture), IClassFixture<SqlServerFixture>;
