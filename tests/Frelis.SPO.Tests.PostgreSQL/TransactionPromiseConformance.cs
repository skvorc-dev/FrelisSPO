using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Promises of the transaction and retry guides on PostgreSQL (card DOCS.PROOF).
public sealed class TransactionPromiseTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.TransactionPromiseTests(fixture), IClassFixture<PostgreSqlFixture>;
