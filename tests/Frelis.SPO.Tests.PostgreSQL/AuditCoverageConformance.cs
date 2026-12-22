using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Audit coverage A & B on PostgreSQL (cards P1.F15.6 and P1.F15.7).
public sealed class AuditLinkTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditLinkTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditOnBehalfTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditOnBehalfTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditCoverageTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditCoverageTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditLinkVisibilityTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditLinkVisibilityTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditClassGateTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditClassGateTests(fixture), IClassFixture<PostgreSqlFixture>;
