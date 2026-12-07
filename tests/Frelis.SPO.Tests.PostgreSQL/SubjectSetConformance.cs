using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class SubjectSetTests(PostgreSqlFixture fixture) : Conformance.SubjectSetTests(fixture), IClassFixture<PostgreSqlFixture>;
