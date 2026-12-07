using Xunit;

namespace Frelis.SPO.Tests.SQLite.Security;

public sealed class ColumnNameInjectionTests(SqliteFixture fixture) : Conformance.Security.ColumnNameInjectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class QueryAndSchemaInjectionTests(SqliteFixture fixture) : Conformance.Security.QueryAndSchemaInjectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class IdentifierInjectionTests(SqliteFixture fixture) : Conformance.Security.IdentifierInjectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class StorageFormatInjectionTests(SqliteFixture fixture) : Conformance.Security.StorageFormatInjectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class FindObjectInjectionTests(SqliteFixture fixture) : Conformance.Security.FindObjectInjectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ValueInjectionTests(SqliteFixture fixture) : Conformance.Security.ValueInjectionTests(fixture), IClassFixture<SqliteFixture>;
