using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Level Security audit entries on PostgreSQL (card P1.F15.5).
public sealed class AuditSecurityTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSecurityTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditRefusedWriteTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditRefusedWriteTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditRefusedBulkTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditRefusedBulkTests(fixture), IClassFixture<PostgreSqlFixture>;
