using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security re-check inside the commit on SQLite (card P1.F14.5).
public sealed class PermissionRefreshTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.PermissionRefreshTests(fixture), IClassFixture<SqliteFixture>;
