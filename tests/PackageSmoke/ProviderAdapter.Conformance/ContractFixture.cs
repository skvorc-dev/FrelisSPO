using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;
using static Frelis.SPO.Abstractions.Providers.SpoCapability;

namespace ProviderAdapter.Conformance;

public sealed class ContractObjectSpaceTests(ContractFixture fixture)
    : ObjectSpaceTests(fixture), IClassFixture<ContractFixture>, IClassFixture<AuxiliaryFixture>;

public sealed class AuxiliaryFixture;

public sealed class ContractQueryTests(ContractFixture fixture) : QueryTests(fixture), IClassFixture<ContractFixture>
{
    protected override bool HasNativeDecimalAndOffset => false;
}

[ConformanceProviderCapabilities(AtomicSaveChanges, Savepoints)]
public sealed class ContractFixture : ProviderFixture
{
    public override ProviderDatabase CreateDatabase() => new ContractDatabase();

    private sealed class ContractDatabase : ProviderDatabase
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"spo-provider-conformance-{Guid.NewGuid():N}.db");

        public override string ConnectionString => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        public override ISpoProvider CreateProvider() => new ContractProvider();

        public override void Execute(string sql)
        {
            using var connection = OpenRaw();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        public override object? Scalar(string sql)
        {
            using var connection = OpenRaw();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }

        public override IReadOnlyList<IReadOnlyList<object?>> Rows(string sql)
        {
            using var connection = OpenRaw();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var rows = new List<IReadOnlyList<object?>>();
            while (reader.Read())
            {
                var values = new object?[reader.FieldCount];
                for (var index = 0; index < values.Length; index++)
                    values[index] = reader.IsDBNull(index) ? null : reader.GetValue(index);
                rows.Add(values);
            }
            return rows;
        }

        public override string GuidLiteral(Guid id) => $"X'{Convert.ToHexString(id.ToByteArray(bigEndian: true))}'";
        public override Guid ToGuid(object stored) => new((byte[])stored, bigEndian: true);
        public override bool ToBoolean(object stored) => Convert.ToInt64(stored, CultureInfo.InvariantCulture) != 0;
        public override DateTime ToUtc(object stored) => new(Convert.ToInt64(stored, CultureInfo.InvariantCulture), DateTimeKind.Utc);
        public override void Dispose() => File.Delete(path);

        private SqliteConnection OpenRaw()
        {
            var connection = new SqliteConnection(ConnectionString);
            try
            {
                connection.Open();
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
    }
}
