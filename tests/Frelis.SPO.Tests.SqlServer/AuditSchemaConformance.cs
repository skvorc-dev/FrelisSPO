using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Audit trail tables and migration streams on SQL Server (card P1.F15.2).
public sealed class AuditSchemaTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSchemaTests(fixture), IClassFixture<SqlServerFixture>;
