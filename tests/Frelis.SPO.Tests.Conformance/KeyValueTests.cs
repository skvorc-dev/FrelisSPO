using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Keys as provider-neutral key values (D-60, R-02): the connection, the ObjectSpace and the schema shape.</summary>
public abstract class KeyValueTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    // Composite keys are not an ORM feature yet; this table only proves that the connection contract carries more than one key value.
    private static readonly SchemaTable Lines = new("Lines",
    [
        new("OrderId", SpoStorageType.Guid, false),
        new("Code", SpoStorageType.String, false),
        new("Quantity", SpoStorageType.Int32, false),
    ], ["OrderId", "Code"]);

    // A key of a Guid and a text is 916 bytes on SQL Server (a text key column is nvarchar(450) until a length can be declared, step F8),
    // above the 900 a clustered key may take: the model is refused there (SPO1104). The provider's own tests cover a key of several values.
    private bool CompositeTextKeyRefused => NewProvider().Name == "SQL Server";

    private ISpoConnection OpenConnection()
    {
        var connection = Db.OpenConnection(NewProvider());
        connection.EnsureSchema(new SchemaModel([Lines]), SpoSchemaMode.CreateOrCheck);
        return connection;
    }

    private ISpoObjectSpace OpenSpace() =>
        new SpoModelBuilder().AddModule<SampleModule>().Build(NewProvider()).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name = "Ann")
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    [ConformanceFact]
    public void ConnectionReadsUpdatesAndDeletesByAKeyOfSeveralValues()
    {
        if (CompositeTextKeyRefused)
            return;

        using var connection = OpenConnection();
        var order = Guid.CreateVersion7();
        using (var tx = connection.BeginTransaction())
        {
            Assert.Empty(connection.Insert(tx, Lines, [order, "A", 1])); // nothing is database-generated yet
            Assert.Empty(connection.Insert(tx, Lines, [order, "B", 2]));
            tx.Commit();
        }

        Assert.Equal(2, connection.ReadRow(Lines, new SpoKeyValue(order, "B"))![2]);
        Assert.Null(connection.ReadRow(Lines, new SpoKeyValue(order, "C")));
        using (var tx = connection.BeginTransaction())
        {
            Assert.Equal(1, connection.Update(tx, Lines, new SpoKeyValue(order, "A"), [new("Quantity", 5)], null, null));
            Assert.Equal(1, connection.Delete(tx, Lines, new SpoKeyValue(order, "B")));
            Assert.Equal(0, connection.Delete(tx, Lines, new SpoKeyValue(order, "B")));
            tx.Commit();
        }
        Assert.Equal(5, connection.ReadRow(Lines, new SpoKeyValue(order, "A"))![2]);
        Assert.Null(connection.ReadRow(Lines, new SpoKeyValue(order, "B")));
    }

    [ConformanceFact]
    public async Task AsyncInsertReturnsNoGeneratedValues()
    {
        if (CompositeTextKeyRefused)
            return;

        await using var connection = OpenConnection();
        await using var tx = await connection.BeginTransactionAsync(CancellationToken.None);
        Assert.Empty(await connection.InsertAsync(tx, Lines, [Guid.CreateVersion7(), "A", 1], CancellationToken.None));
    }

    [ConformanceFact]
    public void KeyWithTheWrongNumberOfValuesIsRejectedBeforeAnySql()
    {
        if (CompositeTextKeyRefused)
            return;

        using var connection = OpenConnection();
        var order = Guid.CreateVersion7();
        Assert.Throws<ArgumentException>(() => connection.ReadRow(Lines, order));
        using var tx = connection.BeginTransaction();
        Assert.Throws<ArgumentException>(() => connection.Delete(tx, Lines, new SpoKeyValue(order, "A", "extra")));
        Assert.Throws<ArgumentException>(() => connection.Update(tx, Lines, order, [new("Quantity", 1)], null, null));
    }

    [ConformanceTheory]
    [InlineData("' OR '1'='1")]
    [InlineData("A'; DELETE FROM Lines; --")]
    [InlineData("A\" OR 1=1 /*")]
    public void HostileKeyValuesStayData(string code)
    {
        if (CompositeTextKeyRefused)
            return;

        using var connection = OpenConnection();
        var order = Guid.CreateVersion7();
        using (var tx = connection.BeginTransaction())
        {
            connection.Insert(tx, Lines, [order, "A", 1]);
            tx.Commit();
        }

        Assert.Null(connection.ReadRow(Lines, new SpoKeyValue(order, code)));
        using (var tx = connection.BeginTransaction())
        {
            Assert.Equal(0, connection.Update(tx, Lines, new SpoKeyValue(order, code), [new("Quantity", 9)], null, null));
            Assert.Equal(0, connection.Delete(tx, Lines, new SpoKeyValue(order, code)));
            tx.Commit();
        }
        Assert.Equal(1, connection.ReadRow(Lines, new SpoKeyValue(order, "A"))![2]);
    }

    [ConformanceFact]
    public async Task GetByKeyValueReturnsTheSameTrackedInstanceAsGetByGuid()
    {
        Guid id;
        using (var seed = OpenSpace())
        {
            id = NewPerson(seed).Id;
            seed.CommitChanges();
        }

        using var space = OpenSpace();
        var byKey = space.GetObjectByKey<Person>(new SpoKeyValue(id))!;
        Assert.Equal("Ann", byKey.Name);
        Assert.Same(byKey, space.GetObjectByKey<Person>(id));
        Assert.Same(byKey, await space.GetObjectByKeyAsync<Person>(SpoKeyValue.FromGuid(id), CancellationToken.None));
        Assert.Null(space.GetObjectByKey<Person>(new SpoKeyValue(Guid.CreateVersion7())));
    }

    [ConformanceFact]
    public async Task KeyThatDoesNotFitTheEntityIsRejected()
    {
        using var space = OpenSpace();
        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<Person>(new SpoKeyValue(1L)));
        Assert.Throws<ArgumentException>(() => space.GetObjectByKey<Person>(new SpoKeyValue(Guid.CreateVersion7(), Guid.CreateVersion7())));
        Assert.Throws<ArgumentNullException>(() => space.GetObjectByKey<Person>((SpoKeyValue)null!));
        await Assert.ThrowsAsync<ArgumentException>(() => space.GetObjectByKeyAsync<Person>(new SpoKeyValue("x"), CancellationToken.None));
    }

    [ConformanceFact]
    public void ConcurrencyConflictNamesTheKey()
    {
        Guid id;
        using (var seed = OpenSpace())
        {
            id = NewPerson(seed).Id;
            seed.CommitChanges();
        }

        using var first = OpenSpace();
        using var second = OpenSpace();
        var winner = second.GetObjectByKey<Person>(id)!;
        var loser = first.GetObjectByKey<Person>(id)!;
        winner.Name = "winner";
        second.CommitChanges();
        loser.Name = "loser";

        var ex = Assert.Throws<SpoConcurrencyException>(first.CommitChanges);
        Assert.Equal(id, ex.Id);
        Assert.Equal(SpoKeyValue.FromGuid(id), ex.Key);
    }

    [ConformanceFact]
    public void MetadataKeyIsTheIdFieldAndNoOtherProperty()
    {
        // The key of hand-written metadata is the Id field (1000001), exactly as for a generated class (D-110); no other property can be a key.
        var entity = new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Line",
        [
            new PropertyMetadata(3, "Quantity", typeof(int), false),
            new PropertyMetadata(2, "Code", typeof(string), false),
            new PropertyMetadata(BaseFieldNumbers.Id, "Id", typeof(Guid), false),
        ]);
        var schema = SchemaBuilder.Build(CompiledModel.Build([entity], NewProvider(), new HashSet<SpoCapability>()));
        var table = Assert.Single(schema.Tables);
        Assert.Equal(["Id"], table.PrimaryKey);

        using var connection = Db.OpenConnection(NewProvider());
        connection.EnsureSchema(schema, SpoSchemaMode.CreateOrCheck);
        connection.EnsureSchema(schema, SpoSchemaMode.CheckOnly);
        var order = Guid.CreateVersion7();
        using (var tx = connection.BeginTransaction())
        {
            connection.Insert(tx, table, [order, "A", 3]);
            tx.Commit();
        }
        Assert.Equal(3, connection.ReadRow(table, SpoKeyValue.FromGuid(order))![2]);
    }
}
