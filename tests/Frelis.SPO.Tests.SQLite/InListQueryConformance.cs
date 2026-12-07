using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F5e.10: IN lists in LINQ and SpoFilter on this provider.

public sealed class QueryInListTests(SqliteFixture fixture) : Conformance.QueryInListTests(fixture), IClassFixture<SqliteFixture>;
