using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Level Values and protected audit values on SQLite (card P1.F15.4).
public sealed class AuditValuesTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditValuesTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditProtectedValueTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditProtectedValueTests(fixture), IClassFixture<SqliteFixture>;
