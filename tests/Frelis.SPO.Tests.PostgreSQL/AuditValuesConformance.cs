using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Level Values and protected audit values on PostgreSQL (card P1.F15.4).
public sealed class AuditValuesTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditValuesTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditProtectedValueTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditProtectedValueTests(fixture), IClassFixture<PostgreSqlFixture>;
