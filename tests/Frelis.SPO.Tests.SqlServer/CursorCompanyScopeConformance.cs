using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class CursorCompanyScopeTests(SqlServerFixture fixture)
    : Conformance.CursorCompanyScopeTests(fixture), IClassFixture<SqlServerFixture>;
