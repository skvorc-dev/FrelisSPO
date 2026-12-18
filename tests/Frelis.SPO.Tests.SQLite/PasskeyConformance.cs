using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Passkey ceremonies on SQLite (card P1.F14.12).
public sealed class PasskeyTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.PasskeyTests(fixture), IClassFixture<SqliteFixture>;
