using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Destroying a subject's key and a tenant's keys on SQLite (card P1.F16.6).
public sealed class KeyDestructionTests(SqliteFixture fixture) : Conformance.KeyDestructionTests(fixture), IClassFixture<SqliteFixture>;
