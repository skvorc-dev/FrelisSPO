using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F19.2: the definition of a view becomes one SELECT with literals when the model is activated, on this provider.

public sealed class ViewDefinitionTests(PostgreSqlFixture fixture) : Conformance.ViewDefinitionTests(fixture), IClassFixture<PostgreSqlFixture>;
