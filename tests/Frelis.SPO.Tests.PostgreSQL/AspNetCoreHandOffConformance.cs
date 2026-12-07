using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Hosting registration, audit/privacy permissions, and ASP.NET Core external-identity hand-off on PostgreSQL (card P1.F14.13).
public sealed class AspNetCoreHandOffTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.AspNetCoreHandOffTests(fixture), IClassFixture<PostgreSqlFixture>;
