using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.2: reference paths in filters and sorts on this provider.

public sealed class ReferencePathTests(PostgreSqlFixture fixture) : Conformance.ReferencePathTests(fixture), IClassFixture<PostgreSqlFixture>;
