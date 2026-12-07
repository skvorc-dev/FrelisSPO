using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.5b: SpoFilter in Where and FindObject on this provider.

public sealed class SpoFilterQueryTests(SqlServerFixture fixture) : Conformance.SpoFilterQueryTests(fixture), IClassFixture<SqlServerFixture>;
