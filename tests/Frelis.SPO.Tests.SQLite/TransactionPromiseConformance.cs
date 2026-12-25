using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Promises of the transaction and retry guides on SQLite (card DOCS.PROOF).
public sealed class TransactionPromiseTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Conformance.TransactionPromiseTests(fixture), IClassFixture<SqliteFixture>;
