using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.4: ToPageAfter, keyset paging with a signed cursor, on this provider.

public sealed class CursorPagingTests(PostgreSqlFixture fixture) : Conformance.CursorPagingTests(fixture), IClassFixture<PostgreSqlFixture>;
