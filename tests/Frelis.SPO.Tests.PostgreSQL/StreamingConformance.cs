using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.6a: streaming on this provider.

public sealed class StreamingTests(PostgreSqlFixture fixture) : Conformance.StreamingTests(fixture), IClassFixture<PostgreSqlFixture>;
