using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class RegisteredScalarParameterTests(SqliteFixture fixture)
    : Conformance.Security.RegisteredScalarParameterTests(fixture), IClassFixture<SqliteFixture>;
