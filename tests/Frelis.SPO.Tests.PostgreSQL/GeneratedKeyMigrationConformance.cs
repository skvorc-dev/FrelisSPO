using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class GeneratedKeyMigrationTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.Conformance.GeneratedKeyMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
