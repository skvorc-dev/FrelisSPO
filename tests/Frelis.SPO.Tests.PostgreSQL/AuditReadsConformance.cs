using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Level Reads A & B on PostgreSQL (cards P1.F15.8 and P1.F15.9).
public sealed class AuditReadQueryTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditReadQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditReadPathTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditReadPathTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditBlockRetryTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditBlockRetryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditHookReadsTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditHookReadsTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditStreamReadsTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditStreamReadsTests(fixture), IClassFixture<PostgreSqlFixture>;
