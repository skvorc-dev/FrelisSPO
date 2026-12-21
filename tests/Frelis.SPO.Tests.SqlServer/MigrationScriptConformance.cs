using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationScriptTests(SqlServerFixture fixture) : Conformance.MigrationScriptTests(fixture), IClassFixture<SqlServerFixture>;
