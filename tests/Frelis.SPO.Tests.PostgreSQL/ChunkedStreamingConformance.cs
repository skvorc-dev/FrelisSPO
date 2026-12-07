using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.6b: chunked streaming on this provider.

public sealed class ChunkedStreamingTests(PostgreSqlFixture fixture) : Conformance.ChunkedStreamingTests(fixture), IClassFixture<PostgreSqlFixture>;
