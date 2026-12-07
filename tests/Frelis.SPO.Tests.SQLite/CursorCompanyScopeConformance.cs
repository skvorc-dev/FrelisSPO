using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class CursorCompanyScopeTests(SqliteFixture fixture)
    : Conformance.CursorCompanyScopeTests(fixture), IClassFixture<SqliteFixture>;
