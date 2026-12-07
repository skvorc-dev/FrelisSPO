using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Level Security audit entries on SQL Server (card P1.F15.5).
public sealed class AuditSecurityTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSecurityTests(fixture), IClassFixture<SqlServerFixture>;
