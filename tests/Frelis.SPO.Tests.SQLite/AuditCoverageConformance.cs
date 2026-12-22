using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Audit coverage A & B on SQLite (cards P1.F15.6 and P1.F15.7).
public sealed class AuditLinkTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditLinkTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditOnBehalfTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditOnBehalfTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditCoverageTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditCoverageTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditLinkVisibilityTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditLinkVisibilityTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditClassGateTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditClassGateTests(fixture), IClassFixture<SqliteFixture>;
