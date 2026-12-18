using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Built-in sign-in on PostgreSQL (card P1.F14.10).
public sealed class SignInTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SignInTests(fixture), IClassFixture<PostgreSqlFixture>;
