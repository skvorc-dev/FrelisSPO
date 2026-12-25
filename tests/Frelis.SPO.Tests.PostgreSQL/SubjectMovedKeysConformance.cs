using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class SubjectMovedKeysTests(PostgreSqlFixture fixture) : Conformance.SubjectMovedKeysTests(fixture), IClassFixture<PostgreSqlFixture>;
