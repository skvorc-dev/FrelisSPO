using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.8: ToSqlString on this provider.

public sealed class ToSqlStringTests(SqliteFixture fixture) : Conformance.ToSqlStringTests(fixture), IClassFixture<SqliteFixture>;
