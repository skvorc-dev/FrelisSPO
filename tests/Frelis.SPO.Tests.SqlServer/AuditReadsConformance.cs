using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Level Reads A & B on SQL Server (cards P1.F15.8 and P1.F15.9).
public sealed class AuditReadQueryTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditReadQueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditReadPathTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditReadPathTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditBlockRetryTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditBlockRetryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditHookReadsTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditHookReadsTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditStreamReadsTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditStreamReadsTests(fixture), IClassFixture<SqlServerFixture>;
