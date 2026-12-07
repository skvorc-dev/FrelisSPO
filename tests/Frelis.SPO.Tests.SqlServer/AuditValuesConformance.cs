using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Level Values and protected audit values on SQL Server (card P1.F15.4).
public sealed class AuditValuesTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditValuesTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditProtectedValueTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditProtectedValueTests(fixture), IClassFixture<SqlServerFixture>;
