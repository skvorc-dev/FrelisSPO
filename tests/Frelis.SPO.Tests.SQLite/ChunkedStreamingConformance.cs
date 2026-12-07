using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.6b: chunked streaming on this provider.

public sealed class ChunkedStreamingTests(SqliteFixture fixture) : Conformance.ChunkedStreamingTests(fixture), IClassFixture<SqliteFixture>;
