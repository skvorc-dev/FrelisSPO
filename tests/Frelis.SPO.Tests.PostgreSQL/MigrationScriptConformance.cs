using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class MigrationScriptTests(PostgreSqlFixture fixture) : Conformance.MigrationScriptTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class MigrationScriptTenantTests(PostgreSqlFixture fixture) : Conformance.MigrationScriptTenantTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class MigrationScriptUpdateStepTests(PostgreSqlFixture fixture) : Conformance.MigrationScriptUpdateStepTests(fixture), IClassFixture<PostgreSqlFixture>;
