using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Security;

// Card P1.F12.8: the injection suites of the other providers, run on SQL Server.

public sealed class ColumnNameInjectionTests(SqlServerFixture fixture) : Conformance.Security.ColumnNameInjectionTests(fixture), IClassFixture<SqlServerFixture>;

// Card P1.F9.17: the suite creates a table with a hostile column and compares catalog reads around a schema check, where one of those
// statements ended as a deadlock victim beside the parallel classes, so it runs without them.
[Collection(SchemaChangeCollection.Name)]
public sealed class QueryAndSchemaInjectionTests(SqlServerFixture fixture) : Conformance.Security.QueryAndSchemaInjectionTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class IdentifierInjectionTests(SqlServerFixture fixture) : Conformance.Security.IdentifierInjectionTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class StorageFormatInjectionTests(SqlServerFixture fixture) : Conformance.Security.StorageFormatInjectionTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class FindObjectInjectionTests(SqlServerFixture fixture) : Conformance.Security.FindObjectInjectionTests(fixture), IClassFixture<SqlServerFixture>;
