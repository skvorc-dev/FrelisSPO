using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Security;

public sealed class ColumnNameInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.ColumnNameInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class QueryAndSchemaInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.QueryAndSchemaInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class IdentifierInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.IdentifierInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class StorageFormatInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.StorageFormatInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class FindObjectInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.FindObjectInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ValueInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.ValueInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;
