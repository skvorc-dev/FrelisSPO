using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SubjectMovedKeysTests(SqliteFixture fixture) : Conformance.SubjectMovedKeysTests(fixture), IClassFixture<SqliteFixture>;
