using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Level Changes audit entries on SQL Server (card P1.F15.3).
public sealed class AuditChangesTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditChangesTests(fixture), IClassFixture<SqlServerFixture>;
