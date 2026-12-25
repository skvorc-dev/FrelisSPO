using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The re-check of the writes that do not go through a commit (card P1.F14.5).
[Collection(SchemaChangeCollection.Name)]
public sealed class DirectWriteRecheckTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.DirectWriteRecheckTests(fixture), IClassFixture<SqlServerFixture>;
