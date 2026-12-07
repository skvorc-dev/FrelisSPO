using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// A delayed field that is also protected or searchable, and a delayed field of a shared base class, on PostgreSQL (card P1.F5e.8).
public sealed class DelayedProtectedTests(PostgreSqlFixture fixture) : Conformance.DelayedProtectedTests(fixture), IClassFixture<PostgreSqlFixture>;
