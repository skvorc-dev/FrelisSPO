using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Built-in user administration on PostgreSQL (card P1.F14.9).
public sealed class UserServiceTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.UserServiceTests(fixture), IClassFixture<PostgreSqlFixture>;
