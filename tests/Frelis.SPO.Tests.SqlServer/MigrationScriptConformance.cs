using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class MigrationScriptTests(SqlServerFixture fixture) : Conformance.MigrationScriptTests(fixture), IClassFixture<SqlServerFixture>;
