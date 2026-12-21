using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class GeneratedKeyMigrationTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.Conformance.GeneratedKeyMigrationTests(fixture), IClassFixture<SqlServerFixture>;
