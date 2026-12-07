using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.4: ToPageAfter, keyset paging with a signed cursor, on this provider.

public sealed class CursorPagingTests(SqlServerFixture fixture) : Conformance.CursorPagingTests(fixture), IClassFixture<SqlServerFixture>;
