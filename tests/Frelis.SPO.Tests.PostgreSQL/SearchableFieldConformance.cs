using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Searchable protected fields on PostgreSQL (card P1.F16.5).
public sealed class SearchableFieldTests(PostgreSqlFixture fixture) : Conformance.SearchableFieldTests(fixture), IClassFixture<PostgreSqlFixture>;
