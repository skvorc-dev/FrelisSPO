using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using SqliteDatabase = Frelis.SPO.Tests.SQLite.SqliteDatabase;

namespace ProviderAdapter.Conformance;

public sealed class ContractObjectSpaceTests(ContractFixture fixture) : ObjectSpaceTests(fixture), IClassFixture<ContractFixture>;

public sealed class ContractQueryTests(ContractFixture fixture) : QueryTests(fixture), IClassFixture<ContractFixture>
{
    protected override bool HasNativeDecimalAndOffset => false;
}

public sealed class ContractFixture : ProviderFixture
{
    public override ProviderDatabase CreateDatabase() => new ContractDatabase();

    private sealed class ContractDatabase : ProviderDatabase
    {
        private readonly SqliteDatabase raw = new();

        public override string ConnectionString => raw.ConnectionString;
        public override ISpoProvider CreateProvider() => new ContractProvider();
        public override void Execute(string sql) => raw.Execute(sql);
        public override object? Scalar(string sql) => raw.Scalar(sql);
        public override IReadOnlyList<IReadOnlyList<object?>> Rows(string sql) => raw.Rows(sql);
        public override string QueryPlan(string sql) => raw.QueryPlan(sql);
        public override string GuidLiteral(Guid id) => raw.GuidLiteral(id);
        public override Guid ToGuid(object stored) => raw.ToGuid(stored);
        public override bool ToBoolean(object stored) => raw.ToBoolean(stored);
        public override DateTime ToUtc(object stored) => raw.ToUtc(stored);
        public override string SchemaFingerprint() => raw.SchemaFingerprint();
        public override IReadOnlyList<string> TableNames() => raw.TableNames();
        protected override void CreateStampedSchema(SchemaModel schema) => CreateStampedSchemaOf(raw, schema);
        public override IReadOnlyList<string> ColumnNames(string table) => raw.ColumnNames(table);
        public override void RenameForeignKey(string table, string name, string newName) => raw.RenameForeignKey(table, name, newName);
        public override void DropForeignKeys(string table) => raw.DropForeignKeys(table);
        public override void ExecuteWithoutForeignKeys(string table, string sql) => raw.ExecuteWithoutForeignKeys(table, sql);
        public override IndexShape? IndexDescription(string table, string name) => raw.IndexDescription(table, name);
        public override string UnrebuiltIndexSql(string name, string table, string column, string otherColumn) =>
            raw.UnrebuiltIndexSql(name, table, column, otherColumn);
        public override string? PrimaryKeyColumn(string table) => raw.PrimaryKeyColumn(table);
        public override long StoredLength(string table, string column) => raw.StoredLength(table, column);
        public override string ColumnType(string table, string column) => raw.ColumnType(table, column);
        public override ValueFailure CaptureValueError(Action action) => raw.CaptureValueError(action);
        public override void Dispose() => raw.Dispose();
    }
}
