using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.2: reference paths in filters and sorts on this provider.

public sealed class ReferencePathTests(SqlServerFixture fixture) : Conformance.ReferencePathTests(fixture), IClassFixture<SqlServerFixture>;
