using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Level Reads A & B on SQLite (cards P1.F15.8 and P1.F15.9).
public sealed class AuditReadQueryTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditReadQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditReadPathTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditReadPathTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditBlockRetryTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditBlockRetryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditHookReadsTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditHookReadsTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditStreamReadsTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditStreamReadsTests(fixture), IClassFixture<SqliteFixture>;
