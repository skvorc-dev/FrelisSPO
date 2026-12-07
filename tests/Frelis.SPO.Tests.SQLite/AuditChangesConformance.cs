using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Level Changes audit entries on SQLite (card P1.F15.3).
public sealed class AuditChangesTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditChangesTests(fixture), IClassFixture<SqliteFixture>;
