using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class AliasValueTests(PostgreSqlFixture fixture) : Conformance.AliasValueTests(fixture), IClassFixture<PostgreSqlFixture>;
