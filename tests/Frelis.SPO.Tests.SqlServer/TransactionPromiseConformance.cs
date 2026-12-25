using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Promises of the transaction and retry guides on SqlServer (card DOCS.PROOF).
public sealed class TransactionPromiseTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.TransactionPromiseTests(fixture), IClassFixture<SqlServerFixture>;
