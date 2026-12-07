using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Parameter values on request on PostgreSQL (card P1.F23.4).
[Collection(ProcessListenerCollection.Name)]
public sealed class ValueLoggingTests(PostgreSqlFixture fixture) : Conformance.ValueLoggingTests(fixture), IClassFixture<PostgreSqlFixture>;
