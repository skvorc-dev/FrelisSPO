using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class CursorCompanyScopeTests(PostgreSqlFixture fixture)
    : Conformance.CursorCompanyScopeTests(fixture), IClassFixture<PostgreSqlFixture>;
