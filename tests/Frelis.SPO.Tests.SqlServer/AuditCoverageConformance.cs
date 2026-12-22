using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Audit coverage A & B on SQL Server (cards P1.F15.6 and P1.F15.7).
public sealed class AuditLinkTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditLinkTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditOnBehalfTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditOnBehalfTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditCoverageTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditCoverageTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditLinkVisibilityTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditLinkVisibilityTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditClassGateTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditClassGateTests(fixture), IClassFixture<SqlServerFixture>;
