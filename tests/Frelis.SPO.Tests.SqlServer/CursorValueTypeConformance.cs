using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class CursorValueTypeTests(SqlServerFixture fixture) : Conformance.CursorValueTypeTests(fixture), IClassFixture<SqlServerFixture>;
