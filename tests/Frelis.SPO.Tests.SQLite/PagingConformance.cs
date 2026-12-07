using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.3: ToPage with counts and totals on this provider.

public sealed class PagingTests(SqliteFixture fixture) : Conformance.PagingTests(fixture), IClassFixture<SqliteFixture>;
