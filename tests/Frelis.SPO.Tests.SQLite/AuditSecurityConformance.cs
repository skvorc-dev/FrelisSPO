using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Level Security audit entries on SQLite (card P1.F15.5).
public sealed class AuditSecurityTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSecurityTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditRefusedWriteTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditRefusedWriteTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditRefusedBulkTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditRefusedBulkTests(fixture), IClassFixture<SqliteFixture>;
