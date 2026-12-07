using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SubjectSetTests(SqliteFixture fixture) : Conformance.SubjectSetTests(fixture), IClassFixture<SqliteFixture>;
