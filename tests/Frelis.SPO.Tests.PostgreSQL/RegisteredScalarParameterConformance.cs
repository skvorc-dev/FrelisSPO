using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class RegisteredScalarParameterTests(PostgreSqlFixture fixture)
    : Conformance.Security.RegisteredScalarParameterTests(fixture), IClassFixture<PostgreSqlFixture>;
