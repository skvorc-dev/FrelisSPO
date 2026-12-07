using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class CursorValueTypeTests(SqliteFixture fixture) : Conformance.CursorValueTypeTests(fixture), IClassFixture<SqliteFixture>;
