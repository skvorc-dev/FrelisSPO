using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class LegacyAuditColumnTests(SqliteFixture fixture) : Conformance.LegacyAuditColumnTests(fixture), IClassFixture<SqliteFixture>;
