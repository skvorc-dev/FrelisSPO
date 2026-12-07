using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.4: ToPageAfter, keyset paging with a signed cursor, on this provider.

public sealed class CursorPagingTests(SqliteFixture fixture) : Conformance.CursorPagingTests(fixture), IClassFixture<SqliteFixture>;
