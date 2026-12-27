using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class ReleaseUpgradeTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.UpgradeFixtures.ReleaseUpgradeTests(fixture, "sqlite"), IClassFixture<SqliteFixture>;
