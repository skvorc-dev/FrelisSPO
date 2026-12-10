using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class ExistingViewSecurityTests(SqliteFixture fixture)
    : Conformance.ExistingViewSecurityTests(fixture), IClassFixture<SqliteFixture>;
