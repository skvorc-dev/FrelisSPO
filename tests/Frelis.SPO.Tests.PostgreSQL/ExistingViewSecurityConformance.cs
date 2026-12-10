using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class ExistingViewSecurityTests(PostgreSqlFixture fixture)
    : Conformance.ExistingViewSecurityTests(fixture), IClassFixture<PostgreSqlFixture>;
