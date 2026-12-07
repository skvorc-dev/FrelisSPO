using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.8: ToSqlString on this provider.

public sealed class ToSqlStringTests(SqlServerFixture fixture) : Conformance.ToSqlStringTests(fixture), IClassFixture<SqlServerFixture>;
