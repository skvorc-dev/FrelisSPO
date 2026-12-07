using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Parameter values on request on SqlServer (card P1.F23.4).
[Collection(ProcessListenerCollection.Name)]
public sealed class ValueLoggingTests(SqlServerFixture fixture) : Conformance.ValueLoggingTests(fixture), IClassFixture<SqlServerFixture>;
