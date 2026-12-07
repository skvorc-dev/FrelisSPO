using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Audit trail tables and migration streams on SQLite (card P1.F15.2).
public sealed class AuditSchemaTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSchemaTests(fixture), IClassFixture<SqliteFixture>;
