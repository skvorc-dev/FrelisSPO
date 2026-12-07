using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SubjectMovedMultiHopTests(SqliteFixture fixture) : Conformance.SubjectMovedMultiHopTests(fixture), IClassFixture<SqliteFixture>;
