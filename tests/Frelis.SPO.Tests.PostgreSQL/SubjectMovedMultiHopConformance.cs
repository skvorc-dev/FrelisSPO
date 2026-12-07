using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class SubjectMovedMultiHopTests(PostgreSqlFixture fixture) : Conformance.SubjectMovedMultiHopTests(fixture), IClassFixture<PostgreSqlFixture>;
