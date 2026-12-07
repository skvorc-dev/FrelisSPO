using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Metrics on PostgreSQL (card P1.F23.3).
[Collection(ProcessListenerCollection.Name)]
public sealed class MetricsTests(PostgreSqlFixture fixture) : Conformance.MetricsTests(fixture), IClassFixture<PostgreSqlFixture>;
