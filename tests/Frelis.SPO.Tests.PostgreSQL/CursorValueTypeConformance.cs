using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class CursorValueTypeTests(PostgreSqlFixture fixture) : Conformance.CursorValueTypeTests(fixture), IClassFixture<PostgreSqlFixture>;
