using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.5b: SpoFilter in Where and FindObject on this provider.

public sealed class SpoFilterQueryTests(SqliteFixture fixture) : Conformance.SpoFilterQueryTests(fixture), IClassFixture<SqliteFixture>;
