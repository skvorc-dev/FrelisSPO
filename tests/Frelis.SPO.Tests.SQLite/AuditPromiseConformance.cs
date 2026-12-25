using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Promises of the audit guide on SQLite (card DOCS.PROOF).
public sealed class AuditPromiseTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditPromiseTests(fixture), IClassFixture<SqliteFixture>;
