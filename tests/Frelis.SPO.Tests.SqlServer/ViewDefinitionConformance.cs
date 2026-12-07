using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F19.2: the definition of a view becomes one SELECT with literals when the model is activated, on this provider.

public sealed class ViewDefinitionTests(SqlServerFixture fixture) : Conformance.ViewDefinitionTests(fixture), IClassFixture<SqlServerFixture>;
