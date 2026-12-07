using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The spans of FrankenSPO on SqlServer (card P1.F23.2).
[Collection(ProcessListenerCollection.Name)]
public sealed class ActivityTests(SqlServerFixture fixture) : Conformance.ActivityTests(fixture), IClassFixture<SqlServerFixture>;
