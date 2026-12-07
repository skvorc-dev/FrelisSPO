using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.6a: streaming on this provider.

public sealed class StreamingTests(SqlServerFixture fixture) : Conformance.StreamingTests(fixture), IClassFixture<SqlServerFixture>;
