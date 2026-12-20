using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class MigrationScriptTests(PostgreSqlFixture fixture) : Conformance.MigrationScriptTests(fixture), IClassFixture<PostgreSqlFixture>;
