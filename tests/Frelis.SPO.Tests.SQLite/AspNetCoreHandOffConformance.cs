using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Hosting registration, audit/privacy permissions, and ASP.NET Core external-identity hand-off on SQLite (card P1.F14.13).
public sealed class AspNetCoreHandOffTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.AspNetCoreHandOffTests(fixture), IClassFixture<SqliteFixture>;
