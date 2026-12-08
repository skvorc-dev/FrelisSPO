using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

public enum Tint : byte { Gold = 1, Silver = 2 }

// Every text format at once: TextLower keys, TextCamelCase enums, TextUtc DateTimeOffset and DateTime (S-33, S-24b, S-30 formats).
[SpoEntity("e0b7c4d2-8a19-4f3e-b6d5-3c9a1f7e2d08")]
public partial class FormatRecord : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(3)] public Tint Tone { get => field; set => SetPropertyValue(nameof(Tone), ref field, value); }
    [SpoField(4)] public DateTimeOffset Seen { get => field; set => SetPropertyValue(nameof(Seen), ref field, value); }
    [SpoField(5)] public DateTime Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
}

public sealed class FormatModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FormatRecord.SpoMetadata];
}

// The S-07a payloads, through the text formats, and the hostile names of S-26 and S-31/S-32. The S-40 connection hook is SQLite-only.
public abstract class StorageFormatInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly EntityId Entity = new(new Guid("e0b7c4d2-8a19-4f3e-b6d5-3c9a1f7e2d09"));
    private static readonly DateTimeOffset Moment = new(2026, 12, 31, 23, 30, 15, 123, TimeSpan.Zero);

    private static SpoStorageFormats TextFormats => new()
    {
        Guid = SpoGuidFormat.TextLower,
        DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
        DateTime = SpoDateTimeFormat.TextUtc,
        Enum = SpoEnumFormat.TextCamelCase,
    };

    private ISpoObjectSpace Open(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<FormatModule>().UseStorageFormats(TextFormats).UseSchemaMode(mode)
            .Build(NewProvider()).OpenObjectSpace(Db);

    private static FormatRecord Record(ISpoObjectSpace space, string name, Tint tone = Tint.Gold, DateTime? due = null)
    {
        var created = space.CreateObject<FormatRecord>();
        created.Name = name;
        created.Note = name;
        created.Tone = tone;
        created.Seen = Moment;
        created.Due = due ?? new DateTime(2026, 12, 31, 23, 30, 15, DateTimeKind.Utc);
        return created;
    }

    private void Execute(string sql)
    {
        Db.Execute(Db.Ddl(sql));
    }

    private string Snapshot() => Db.SchemaFingerprint();

    private static List<string> Names(IEnumerable<FormatRecord> rows) => [.. rows.Select(r => r.Name)];

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.Payloads), MemberType = typeof(ValueInjectionTests))]
    public void PayloadIsStoredAndReadBackUnchangedUnderEveryTextFormat(string payload)
    {
        if (payload.Contains('\0') && NulRefused)
            return; // PostgreSQL text does not support the null character (0x00) and the SQL Server provider refuses it; ValueInjectionTests checks the refusal

        Guid id;
        using (var space = Open())
        {
            id = Record(space, payload).Id;
            space.CommitChanges();
        }

        using var check = Open();
        var read = check.GetObjectByKey<FormatRecord>(id);
        Assert.NotNull(read);
        Assert.Equal(payload, read.Name);
        Assert.Equal(payload, read.Note);
        Assert.Equal(Tint.Gold, read.Tone);
        Assert.Equal(Moment, read.Seen);
        Assert.Equal(DateTimeKind.Utc, read.Due.Kind);
    }

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.Payloads), MemberType = typeof(ValueInjectionTests))]
    public void WhereOnHostileTextWithTextEnumAndTextUtcMatchesExactlyTheRightRows(string payload)
    {
        if (payload.Contains('\0') && NulRefused)
            return; // PostgreSQL text does not support the null character (0x00) and the SQL Server provider refuses it; ValueInjectionTests checks the refusal

        var names = new[] { payload, payload + "x", "x" + payload, "other" };
        using (var space = Open())
        {
            foreach (var name in names)
                Record(space, name, name == "other" ? Tint.Silver : Tint.Gold);
            space.CommitChanges();
        }

        using var check = Open();
        var query = check.Query<FormatRecord>();
        Assert.Equal(
            names.Where(n => n == payload).Order(StringComparer.Ordinal),
            Names(query.Where(x => x.Name == payload && x.Tone == Tint.Gold).ToList()).Order(StringComparer.Ordinal));
        Assert.Equal(
            names.Where(n => n == payload).Order(StringComparer.Ordinal),
            Names(query.Where(x => x.Name == payload && x.Seen == Moment).ToList()).Order(StringComparer.Ordinal));
        Assert.Equal(names.Length, query.Count());
    }

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.MatchingPayloads), MemberType = typeof(ValueInjectionTests))]
    public void InstantComparisonOnTextUtcIgnoresTheTextAroundIt(string payload)
    {
        var early = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        var late = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var space = Open())
        {
            Record(space, payload, due: early);
            Record(space, payload + "late", due: late);
            Record(space, "other", due: late);
            space.CommitChanges();
        }

        using var check = Open();
        var cutoff = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        Assert.Equal(
            new[] { payload + "late", "other" }.Order(StringComparer.Ordinal),
            Names(check.Query<FormatRecord>().Where(x => x.Due > cutoff).ToList()).Order(StringComparer.Ordinal));
        Assert.Equal(
            new[] { payload },
            Names(check.Query<FormatRecord>().Where(x => x.Name == payload && x.Due == early).ToList()));
    }

    [ConformanceTheory]
    [MemberData(nameof(IdentifierInjectionTests.HostileNames), MemberType = typeof(IdentifierInjectionTests))]
    public void HostileModelWideBaseColumnRenameIsRejectedUnderTextFormats(string name)
    {
        if (IsLegalLength(name))
            return; // a limit above this length makes the name legal; the longer case is rejected
        var builder = new SpoModelBuilder().AddModule<FormatModule>().UseStorageFormats(TextFormats)
            .UseBaseObject(o => o.Column(SpoBaseColumn.ModifiedAt, name));
        var ex = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceTheory]
    [MemberData(nameof(IdentifierInjectionTests.HostileNames), MemberType = typeof(IdentifierInjectionTests))]
    public void HostileEntityBaseColumnRenameIsRejectedUnderTextFormats(string name)
    {
        if (IsLegalLength(name))
            return; // a limit above this length makes the name legal; the longer case is rejected
        var settings = new SpoBaseObjectSettings(null, null, ModifiedAtColumn: name);
        HostileMetadataModule.Use(new EntityMetadata(Entity, "App.Thing",
            [new PropertyMetadata(1000003, "ModifiedAt", typeof(DateTime), false)], null, null, settings));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HostileMetadataModule>()
            .UseStorageFormats(TextFormats).Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceTheory]
    [MemberData(nameof(IdentifierInjectionTests.BlankNames), MemberType = typeof(IdentifierInjectionTests))]
    public void BlankEntityBaseColumnRenameIsRejectedUnderTextFormats(string name)
    {
        var settings = new SpoBaseObjectSettings(null, null, CreatedAtColumn: name);
        HostileMetadataModule.Use(new EntityMetadata(Entity, "App.Thing",
            [new PropertyMetadata(1000002, "CreatedAt", typeof(DateTime), false)], null, null, settings));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HostileMetadataModule>()
            .UseStorageFormats(TextFormats).Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceTheory]
    [MemberData(nameof(QueryAndSchemaInjectionTests.HostileTableNames), MemberType = typeof(QueryAndSchemaInjectionTests))]
    public void HostileTableNameIsRejectedUnderTextFormats(string table)
    {
        if (IsLegalLength(table))
            return; // a limit above this length makes the name legal; the longer case is rejected
        HostileMetadataModule.Use(new EntityMetadata(Entity, "App.Thing",
            [new PropertyMetadata(1, "Name", typeof(string), false)], null, table));
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HostileMetadataModule>()
            .UseStorageFormats(TextFormats).Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    // The table of FormatRecord with TEXT where the text formats store TEXT: audit times, the enum, the instants and the key.
    private void CreateTextTable(string extraColumns = "") => Execute(
        "CREATE TABLE \"FormatRecord\" (\"Id\" GUIDTEXT NOT NULL, \"CreatedAt\" UTCTEXT NOT NULL, \"ModifiedAt\" UTCTEXT NOT NULL, " +
        "\"IsDeleted\" BOOL NOT NULL, \"DeletedAt\" UTCTEXT, \"Version\" INTEGER NOT NULL, \"CreatedBy\" TEXT250, \"ModifiedBy\" TEXT250, \"DeletedBy\" TEXT250, \"Name\" TEXT NOT NULL, \"Note\" TEXT, " +
        $"\"Tone\" {Db.EnumTextColumnType} NOT NULL, \"Seen\" UTCTEXT NOT NULL, \"Due\" UTCTEXT NOT NULL{extraColumns}, PRIMARY KEY (\"Id\"))");

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    [ConformanceTheory]
    [MemberData(nameof(QueryAndSchemaInjectionTests.HostileColumnNames), MemberType = typeof(QueryAndSchemaInjectionTests))]
    public void CheckOnlyRejectsAHostileExtraColumnUnderTextFormatsAndRunsNoDdl(string column)
    {
        CreateTextTable($", {Quote(column)} TEXT NOT NULL");
        var before = Snapshot();
        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(mode: SpoSchemaMode.CheckOnly));
        Assert.Equal((SpoSchemaMismatchKind.ExtraColumn, "FormatRecord", column), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal(before, Snapshot());
    }

    [ConformanceTheory]
    [MemberData(nameof(QueryAndSchemaInjectionTests.HostileColumnNames), MemberType = typeof(QueryAndSchemaInjectionTests))]
    public void CheckOnlyAcceptsAHostileNullableExtraColumnUnderTextFormatsAndRunsNoDdl(string column)
    {
        CreateTextTable($", {Quote(column)} TEXT");
        var before = Snapshot();
        using (var space = Open(mode: SpoSchemaMode.CheckOnly))
            Assert.Empty(space.Query<FormatRecord>().ToList());
        Assert.Equal(before, Snapshot());
    }
}
