using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

public sealed record ValueDto(string Name, string? Note);

// The payloads of S-07a, through the paths added since: single results, Count, Any, projections, and the schema checks.
public abstract class QueryAndSchemaInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    public static TheoryData<string> HostileTableNames() => ToData(
        "bad name", "bad\"name", "x'; DROP TABLE y; --", "[bracket]", "tab\tname", "\0", "é", "\U0001F642",
        new string('a', 64), new string('a', 129), "");

    // "_" is a valid identifier, so it is not in this list; every other name here is rejected.
    public static TheoryData<string> HostileColumnNames() => ToData(
        "Bad\"Name", "Bad]Name", "x\"; DROP TABLE ValueRecord; --", "Bad Name", "Café", "--");

    private static TheoryData<string> ToData(params string[] values)
    {
        var data = new TheoryData<string>();
        foreach (var value in values)
            data.Add(value);
        return data;
    }

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<ValueModule>().Build(NewProvider()).OpenObjectSpace(Db);

    private static List<string> Names(IEnumerable<ValueRecord> rows) => [.. rows.Select(r => r.Name)];

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.Payloads), MemberType = typeof(ValueInjectionTests))]
    public void SingleResultCountAndAnyMatchLinqForPayload(string payload)
    {
        if (payload.Contains('\0') && NulRefused)
            return; // PostgreSQL text does not support the null character (0x00) and the SQL Server provider refuses it; ValueInjectionTests checks the refusal

        var names = new[] { payload, "pre" + payload, "other" };
        using (var space = Open())
        {
            foreach (var name in names)
                {
                    var valueRecord = space.CreateObject<ValueRecord>();
                    valueRecord.Name = name;
                    valueRecord.Note = name;
                    valueRecord.Number = 1;
                }
            space.CommitChanges();
        }

        using var check = Open();
        var query = check.Query<ValueRecord>();
        Assert.Equal(names.Count(n => n == payload), query.Count(x => x.Name == payload));
        Assert.Equal(names.Any(n => n == payload), query.Any(x => x.Name == payload));
        Assert.Equal(payload, query.First(x => x.Name == payload).Name);
        Assert.Equal(names.Length, query.Count());
    }

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.Payloads), MemberType = typeof(ValueInjectionTests))]
    public void ProjectionToDtoMatchesLinqForPayload(string payload)
    {
        if (payload.Contains('\0') && NulRefused)
            return; // PostgreSQL text does not support the null character (0x00) and the SQL Server provider refuses it; ValueInjectionTests checks the refusal

        var names = new[] { payload, "pre" + payload, "other" };
        using (var space = Open())
        {
            foreach (var name in names)
                {
                    var valueRecord = space.CreateObject<ValueRecord>();
                    valueRecord.Name = name;
                    valueRecord.Note = name;
                    valueRecord.Number = 1;
                }
            space.CommitChanges();
        }

        using var check = Open();
        var expected = names.Where(n => n == payload).Select(n => new ValueDto(n, n)).ToList();
        var actual = check.Query<ValueRecord>().Where(x => x.Name == payload).Select(x => new ValueDto(x.Name, x.Note)).ToList();
        Assert.Equal(expected, actual);
        Assert.Equal(names.Length, check.Query<ValueRecord>().Count());
    }

    [ConformanceTheory]
    [MemberData(nameof(HostileTableNames))]
    public void HostileExplicitTableNameIsRejectedWithSnakeCase(string table)
    {
        if (IsLegalLength(table))
            return; // a limit above this length makes the name legal; the longer case is rejected
        HostileMetadataModule.Use(new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Thing", [new PropertyMetadata(1, "Name", typeof(string), false)], null, table));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HostileMetadataModule>()
            .UseNamingConvention(SpoNamingConvention.SnakeCase).Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    public static TheoryData<string> HostilePrefixes() => ToData(
        "bad prefix_", "bad\"prefix_", "x'; DROP TABLE y; --", "[bracket]_", "tab\tprefix_", "\0", "é_", "\U0001F642_",
        "1prefix_", new string('a', 60), new string('a', 125));

    [ConformanceTheory]
    [MemberData(nameof(HostilePrefixes))]
    public void HostileApplicationPrefixIsRejected(string prefix)
    {
        if (IsLegalLength(prefix, "Thing".Length))
            return; // the prefix and the table name still fit the provider's limit
        HostileMetadataModule.Use(new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Thing", [new PropertyMetadata(1, "Name", typeof(string), false)]));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HostileMetadataModule>()
            .UseTablePrefix(prefix).Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceTheory]
    [MemberData(nameof(HostilePrefixes))]
    public void HostileEntityPrefixIsRejected(string prefix)
    {
        if (IsLegalLength(prefix, "Thing".Length))
            return; // the prefix and the table name still fit the provider's limit
        HostileMetadataModule.Use(new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Thing", [new PropertyMetadata(1, "Name", typeof(string), false)], tablePrefix: prefix));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HostileMetadataModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    // A converted name is only as valid as its C# name: SnakeCase adds underscores and lower case, so a non-ASCII
    // C# name is still rejected (SPO1003) before any SQL is written.
    [ConformanceTheory]
    [MemberData(nameof(HostileColumnNames))]
    public void HostileColumnNameIsRejectedWithSnakeCase(string column)
    {
        HostileMetadataModule.Use(new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Thing", [new PropertyMetadata(1, column, typeof(string), false)]));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HostileMetadataModule>()
            .UseNamingConvention(SpoNamingConvention.SnakeCase).Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    private void Run(string sql) => Db.Execute(Db.Ddl(sql));

    private string Snapshot() => Db.SchemaFingerprint();

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    // The table the model generates for ValueRecord, with the Name column replaceable and extra columns appended.
    private void CreateValueRecordTable(string nameColumn, string extraColumns = "") =>
        Run("CREATE TABLE \"ValueRecord\" (\"Id\" BLOB NOT NULL, \"CreatedAt\" TICKS NOT NULL, \"ModifiedAt\" TICKS NOT NULL, " +
            "\"IsDeleted\" BOOL NOT NULL, \"DeletedAt\" TICKS, \"Version\" INTEGER NOT NULL, \"CreatedBy\" TEXT250, \"ModifiedBy\" TEXT250, \"DeletedBy\" TEXT250, " +
            $"{nameColumn}, \"Note\" TEXT, \"Number\" INT32 NOT NULL{extraColumns}, PRIMARY KEY (\"Id\"))");

    private ISpoObjectSpace OpenCheckOnly() =>
        new SpoModelBuilder().AddModule<ValueModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())
            .OpenObjectSpace(Db);

    [ConformanceTheory]
    [MemberData(nameof(HostileColumnNames))]
    public void CheckOnlyRejectsHostileExtraNotNullColumnAndRunsNoDdl(string column)
    {
        CreateValueRecordTable("\"Name\" TEXT NOT NULL", $", {Quote(column)} TEXT NOT NULL");
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.ExtraColumn, "ValueRecord", column), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceTheory]
    [MemberData(nameof(HostileColumnNames))]
    public void CheckOnlyAllowsHostileExtraNullableColumnAndRunsNoDdl(string column)
    {
        CreateValueRecordTable("\"Name\" TEXT NOT NULL", $", {Quote(column)} TEXT");
        var before = Snapshot();
        using (var space = OpenCheckOnly())
            Assert.Empty(space.Query<ValueRecord>().ToList());
        Assert.Equal(before, Snapshot());
    }

    [ConformanceTheory]
    [MemberData(nameof(HostileColumnNames))]
    public void CheckOnlyReportsHostileColumnInPlaceOfModelColumnAndRunsNoDdl(string column)
    {
        CreateValueRecordTable($"{Quote(column)} TEXT NOT NULL");
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => OpenCheckOnly());
        Assert.Equal((SpoSchemaMismatchKind.MissingColumn, "ValueRecord", "Name"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }
}
