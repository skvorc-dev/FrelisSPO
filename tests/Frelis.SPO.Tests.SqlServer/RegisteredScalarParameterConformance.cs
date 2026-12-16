using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class RegisteredScalarParameterTests(SqlServerFixture fixture)
    : Conformance.Security.RegisteredScalarParameterTests(fixture), IClassFixture<SqlServerFixture>;
