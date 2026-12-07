using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.5b: SpoFilter in Where and FindObject on this provider.

public sealed class SpoFilterQueryTests(PostgreSqlFixture fixture) : Conformance.SpoFilterQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
