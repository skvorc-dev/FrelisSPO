using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Metrics on SqlServer (card P1.F23.3).
[Collection(ProcessListenerCollection.Name)]
public sealed class MetricsTests(SqlServerFixture fixture) : Conformance.MetricsTests(fixture), IClassFixture<SqlServerFixture>;
