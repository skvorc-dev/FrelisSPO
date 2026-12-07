using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Metrics on SQLite (card P1.F23.3).
[Collection(ProcessListenerCollection.Name)]
public sealed class MetricsTests(SqliteFixture fixture) : Conformance.MetricsTests(fixture), IClassFixture<SqliteFixture>;
