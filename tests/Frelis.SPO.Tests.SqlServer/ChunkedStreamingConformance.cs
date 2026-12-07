using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.6b: chunked streaming on this provider.

public sealed class ChunkedStreamingTests(SqlServerFixture fixture) : Conformance.ChunkedStreamingTests(fixture), IClassFixture<SqlServerFixture>;
