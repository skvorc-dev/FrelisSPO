using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The permission snapshot provider on SQLite (card P1.F14.16).
public sealed class PermissionSnapshotProviderTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.PermissionSnapshotProviderTests(fixture), IClassFixture<SqliteFixture>;
