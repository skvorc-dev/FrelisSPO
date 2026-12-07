using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Level Security audit entries on SQLite (card P1.F15.5).
public sealed class AuditSecurityTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSecurityTests(fixture), IClassFixture<SqliteFixture>;
