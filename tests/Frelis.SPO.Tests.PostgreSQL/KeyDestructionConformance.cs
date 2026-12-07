using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Destroying a subject's key and a tenant's keys on PostgreSQL (card P1.F16.6).
public sealed class KeyDestructionTests(PostgreSqlFixture fixture) : Conformance.KeyDestructionTests(fixture), IClassFixture<PostgreSqlFixture>;
