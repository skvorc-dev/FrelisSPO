using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.2: reference paths in filters and sorts on this provider.

public sealed class ReferencePathTests(SqliteFixture fixture) : Conformance.ReferencePathTests(fixture), IClassFixture<SqliteFixture>;
