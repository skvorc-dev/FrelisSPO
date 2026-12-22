using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Microsoft.Data.Sqlite;
using ProviderAdapter;

var provider = new ContractProvider();
var path = Path.Combine(Path.GetTempPath(), $"spo-provider-contract-{Guid.NewGuid():N}.db");
try
{
    var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
    var model = new SpoModelBuilder().AddModule<ContractModule>().Build(provider);
    const string label = "O'Reilly; ordinary input";
    Guid key;
    await using (var space = model.OpenObjectSpace(connectionString))
    {
        var row = space.CreateObject<ContractRow>();
        row.Name = label;
        await space.CommitChangesAsync();
        key = row.Id;
        Require(key.Version == 7, "ObjectSpace did not assign a UUIDv7.");
    }

    var check = new SpoModelBuilder().AddModule<ContractModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(provider);
    await using (var space = check.OpenObjectSpace(connectionString))
    {
        var loaded = space.GetObjectByKey<ContractRow>(key);
        Require(loaded?.Name == label, "The keyed read did not return the saved value.");
        Require(await space.Query<ContractRow>().Where(row => row.Name == label).CountAsync() == 1,
            "The public query contract did not match a parameterized string.");
        space.Delete(loaded!); // The keyed assertion verified that the row exists.
        await space.CommitChangesAsync();
        Require(space.Query<ContractRow>().Count() == 0, "The public connection contract did not delete the row.");
    }

    const string tableName = "ContractProbe";
    var table = new SchemaTable(tableName, [new SchemaColumn("Id", SpoStorageType.Int64, false)], ["Id"]);
    await using var connection = await ((ISpoProvider)provider).OpenAsync("Data Source=:memory:;Pooling=False", default);
    await connection.EnsureSchemaAsync(new SchemaModel([table]), SpoSchemaMode.CreateOrCheck, default);
    await using (var transaction = await connection.BeginTransactionAsync(default))
    {
        await connection.InsertAsync(transaction, table, [1L], default);
        var savepoint = new SpoSavepoint(0, 1);
        await transaction.CreateSavepointAsync(savepoint, default);
        await connection.InsertAsync(transaction, table, [2L], default);
        await transaction.RollbackToSavepointAsync(savepoint, default);
        var released = new SpoSavepoint(0, 2);
        await transaction.CreateSavepointAsync(released, default);
        await connection.InsertAsync(transaction, table, [3L], default);
        await transaction.ReleaseSavepointAsync(released, default);
        await transaction.CommitAsync(default);
    }

    Require(connection.ReadRow(table, new SpoKeyValue(1L)) is not null, "The committed row is missing.");
    Require(connection.ReadRow(table, new SpoKeyValue(2L)) is null, "The savepoint did not roll its row back.");

    Require(connection.ReadRow(table, new SpoKeyValue(3L)) is not null, "Releasing the savepoint lost its row.");

    var driver = new InvalidOperationException("Driver text sentinel");
    var violation = new SpoUniqueViolationException(driver, tableName, "UniqueProbe", ["Id"]);
    Require(violation.Code == "SPO1028" && ReferenceEquals(driver, violation.InnerException)
        && !violation.Message.Contains(driver.Message, StringComparison.Ordinal), "The constraint mapping exposed driver data.");
    var transient = new SpoTransientException(driver, SpoTransientPhase.BeforeSend);
    Require(transient.Phase == SpoTransientPhase.BeforeSend && ReferenceEquals(driver, transient.InnerException)
        && !transient.Message.Contains(driver.Message, StringComparison.Ordinal), "The transient error lost its safe phase or message.");

    var invalid = SpoValueException.StoredValueInvalid(tableName, "Id");
    Require(invalid.Code == "SPO1036" && invalid.Table == tableName && invalid.Column == "Id", "The invalid value error lost its column.");
    Require(SpoValueException.NullInNotNull(tableName, "Id").Code == "SPO1075", "The NULL read error did not use its stable code.");
    var unsupported = SpoQueryNotSupportedException.ForOperator("Aggregate");
    Require(unsupported.Code == "SPO1013" && unsupported.Operator == "Aggregate", "The query refusal lost its logical operator.");

    Console.WriteLine("Package-only provider passed schema setup, CRUD, parameterized LINQ, savepoint rollback and typed errors.");
}
finally
{
    File.Delete(path);
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

[SpoEntity("0191ab10-1234-7000-8000-0123456789ab")]
public sealed partial class ContractRow : SPOBaseObject
{
    private string name = "";

    [SpoField(1)]
    public string Name
    {
        get => name;
        set => SetPropertyValue(nameof(Name), ref name, value);
    }
}

public sealed class ContractModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ContractRow.SpoMetadata];
}
