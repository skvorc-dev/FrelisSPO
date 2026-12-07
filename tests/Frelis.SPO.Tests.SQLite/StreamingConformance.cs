using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.6a: streaming on this provider.

public sealed class StreamingTests(SqliteFixture fixture) : Conformance.StreamingTests(fixture), IClassFixture<SqliteFixture>;
