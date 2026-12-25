using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationScriptTests(SqlServerFixture fixture) : Conformance.MigrationScriptTests(fixture), IClassFixture<SqlServerFixture>;

[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationScriptTenantTests(SqlServerFixture fixture) : Conformance.MigrationScriptTenantTests(fixture), IClassFixture<SqlServerFixture>;

[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationScriptUpdateStepTests(SqlServerFixture fixture) : Conformance.MigrationScriptUpdateStepTests(fixture), IClassFixture<SqlServerFixture>;
