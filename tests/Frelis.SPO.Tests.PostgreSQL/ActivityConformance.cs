using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The spans of Frelis SPO on PostgreSQL (card P1.F23.2).
[Collection(ProcessListenerCollection.Name)]
public sealed class ActivityTests(PostgreSqlFixture fixture) : Conformance.ActivityTests(fixture), IClassFixture<PostgreSqlFixture>;
