using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Audit trail tables and migration streams on PostgreSQL (card P1.F15.2).
public sealed class AuditSchemaTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
