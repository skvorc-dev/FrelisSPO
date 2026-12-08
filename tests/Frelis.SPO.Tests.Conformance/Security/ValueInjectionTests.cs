using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

[SpoEntity("9d4e2a71-6b3c-4f08-a5d1-2c8e7f0b3a46")]
public partial class ValueRecord : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class ValueModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ValueRecord.SpoMetadata];
}

// Hostile values must stay data on every path that exists on main: Add, Update, Where equality and string matching.
public abstract class ValueInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    private static readonly string[] Hostile =
    [
        "'", "''", "\"", "' OR '1'='1", "' OR 1=1 --", "'; DROP TABLE ValueRecord; --", "/* */", "--", ";",
        "%", "_", "\\", "[", "\0", new string('x', 10_000), "\U0001F642", "e\u0301",
        "x' UNION SELECT Name FROM ValueRecord --",
        // PostgreSQL-specific payloads proven as data on both providers (PG-06):
        "$$", "$$payload$$", "$_$$tag$quote$_$", "$tag$inside$tag$",
        "E'foo'", "E'\\n'", "E'escape\\tstring'", "E'\\\\'",
        "::text", "'1'::integer", "::regclass", "val::bytea",
        ";;", "; SELECT 1;", "; DROP TABLE \"ValueRecord\";", "; UPDATE \"ValueRecord\" SET \"Number\"=0;",
    ];

    public static TheoryData<string> Payloads() => ToData(Hostile);

    // NUL is tested on its own, because it needs the BLOB comparison in the renderer (S-20), not the TEXT one.
    public static TheoryData<string> MatchingPayloads() => ToData(Hostile.Where(p => !p.Contains('\0')));

    private static TheoryData<string> ToData(IEnumerable<string> values)
    {
        var data = new TheoryData<string>();
        foreach (var value in values)
            data.Add(value);
        return data;
    }

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<ValueModule>().Build(NewProvider()).OpenObjectSpace(Db);

    private static List<ValueRecord> Rows(ISpoObjectSpace space) => space.Query<ValueRecord>().ToList();

    private static List<string> Names(IEnumerable<ValueRecord> rows) => [.. rows.Select(r => r.Name)];

    [ConformanceTheory]
    [MemberData(nameof(Payloads))]
    public void PayloadIsStoredAndReadBackUnchanged(string payload)
    {
        if (payload.Contains('\0') && NulRefused)
            return; // the provider refuses the null character (0x00): see NulByteInTextIsRejectedByPostgreSql

        Guid id;
        using (var space = Open())
        {
            var valueRecord = space.CreateObject<ValueRecord>();
            valueRecord.Name = payload;
            valueRecord.Note = payload;
            valueRecord.Number = 1;
            id = valueRecord.Id;
            space.CommitChanges();
        }

        using var check = Open();
        var read = check.GetObjectByKey<ValueRecord>(id);
        Assert.NotNull(read);
        Assert.Equal(payload, read.Name);
        Assert.Equal(payload, read.Note);
        Assert.Single(Rows(check));
    }

    [ConformanceTheory]
    [MemberData(nameof(Payloads))]
    public void PayloadWrittenByUpdateIsReadBackUnchanged(string payload)
    {
        if (payload.Contains('\0') && NulRefused)
            return; // the provider refuses the null character (0x00): see NulByteInTextIsRejectedByPostgreSql

        Guid id;
        using (var space = Open())
        {
            var valueRecord = space.CreateObject<ValueRecord>();
            valueRecord.Name = "plain";
            valueRecord.Number = 1;
            id = valueRecord.Id;
            space.CommitChanges();
        }

        using (var space = Open())
        {
            var record = space.GetObjectByKey<ValueRecord>(id);
            Assert.NotNull(record);
            record.Name = payload;
            record.Note = payload;
            space.CommitChanges();
        }

        using var check = Open();
        var read = check.GetObjectByKey<ValueRecord>(id);
        Assert.NotNull(read);
        Assert.Equal(payload, read.Name);
        Assert.Equal(payload, read.Note);
        Assert.Single(Rows(check));
    }

    [ConformanceTheory]
    [MemberData(nameof(Payloads))]
    public void WhereEqualityReturnsExactlyThatRow(string payload)
    {
        if (payload.Contains('\0') && NulRefused)
            return; // the provider refuses the null character (0x00): see NulByteInTextIsRejectedByPostgreSql

        var names = new[] { payload, payload + "x", "x" + payload, "other" };
        using (var space = Open())
        {
            foreach (var name in names)
                {
                    var valueRecord = space.CreateObject<ValueRecord>();
                    valueRecord.Name = name;
                    valueRecord.Number = 1;
                }
            space.CommitChanges();
        }

        using var check = Open();
        var expected = names.Where(n => n == payload).ToList();
        var actual = Names(check.Query<ValueRecord>().Where(x => x.Name == payload).ToList());
        Assert.Equal(expected, actual);
        Assert.Equal(names.Length, Rows(check).Count);
    }

    [ConformanceTheory]
    [MemberData(nameof(MatchingPayloads))]
    public void StringMatchingTreatsPayloadAsLiteralText(string payload) => AssertStringMatchingIsLiteral(payload);

    [ConformanceFact]
    public void StringMatchingTreatsNulPayloadAsLiteralText()
    {
        if (NulRefused)
            return; // the provider refuses the null character (0x00): see NulByteInTextIsRejectedByPostgreSql
        AssertStringMatchingIsLiteral("\0");
    }

    [ConformanceFact]
    public void NulInsideAStoredValueDoesNotHideItsEnd()
    {
        if (NulRefused)
            return; // the provider refuses the null character (0x00): see NulByteInTextIsRejectedByPostgreSql

        using (var space = Open())
        {
            var valueRecord = space.CreateObject<ValueRecord>();
            valueRecord.Name = "a\0b";
            valueRecord.Number = 1;
            space.CommitChanges();
        }

        using var check = Open();
        var query = check.Query<ValueRecord>();
        Assert.Equal(["a\0b"], Names(query.Where(x => x.Name.EndsWith("b", StringComparison.Ordinal)).ToList()));
        Assert.Equal(["a\0b"], Names(query.Where(x => x.Name.StartsWith("a", StringComparison.Ordinal)).ToList()));
        Assert.Equal(["a\0b"], Names(query.Where(x => x.Name.Contains("\0b", StringComparison.Ordinal)).ToList()));
    }

    [ConformanceFact]
    public void NulByteInTextIsRejectedByPostgreSql()
    {
        if (!NulRefused)
            return;

        using var space = Open();
        var item = space.CreateObject<ValueRecord>();
        item.Name = "a\0b";
        item.Number = 1;
        var ex = Assert.Throws<SpoValueException>(() => space.CommitChanges());
        Assert.Equal("SPO1026", ex.Code);
        Assert.Equal("ValueRecord", ex.Table);
        Assert.Equal("Name", ex.Column);

        // Verify nothing was written
        using (var check = Open())
            Assert.Empty(Rows(check));

        // Verify tracking state was rolled back and space can still save a valid row
        item.Name = "valid";
        space.CommitChanges();

        using (var check = Open())
        {
            var saved = Assert.Single(Rows(check));
            Assert.Equal("valid", saved.Name);
        }
    }

    [ConformanceFact]
    public void UpdateWithNulByteInTextIsRejectedByPostgreSql()
    {
        if (!NulRefused)
            return;

        Guid id;
        using (var space = Open())
        {
            var valueRecord = space.CreateObject<ValueRecord>();
            valueRecord.Name = "clean";
            valueRecord.Number = 1;
            id = valueRecord.Id;
            space.CommitChanges();
        }

        using (var space = Open())
        {
            var item = space.GetObjectByKey<ValueRecord>(id)!;
            item.Name = "bad\0name";
            var ex = Assert.Throws<SpoValueException>(() => space.CommitChanges());
            Assert.Equal("SPO1026", ex.Code);
            Assert.Equal("ValueRecord", ex.Table);
            Assert.Equal("Name", ex.Column);
        }

        using (var check = Open())
            Assert.Equal("clean", check.GetObjectByKey<ValueRecord>(id)!.Name);
    }

    private void AssertStringMatchingIsLiteral(string payload)
    {
        var names = new[] { payload, "pre" + payload + "post", "alpha", "", "a%b", "zzz" };
        using (var space = Open())
        {
            foreach (var name in names)
                {
                    var valueRecord = space.CreateObject<ValueRecord>();
                    valueRecord.Name = name;
                    valueRecord.Number = 1;
                }
            space.CommitChanges();
        }

        using var check = Open();
        var query = check.Query<ValueRecord>();
        // SQL Server's LIKE pattern holds at most 8 000 bytes: a longer text is refused with SPO1231 before any SQL is sent.
        if (NewProvider().Name == "SQL Server" && payload.Length > 1998)
        {
            foreach (var refused in new Action[]
            {
                () => query.Where(x => x.Name.StartsWith(payload, StringComparison.Ordinal)).ToList(),
                () => query.Where(x => x.Name.EndsWith(payload, StringComparison.Ordinal)).ToList(),
                () => query.Where(x => x.Name.Contains(payload, StringComparison.Ordinal)).ToList(),
            })
                Assert.Equal(SpoValueException.MatchTextTooLongCode, Assert.Throws<SpoValueException>(refused).Code);
            Assert.Equal(names.Length, Rows(check).Count);
            return;
        }
        Assert.Equal(
            names.Where(n => n.StartsWith(payload, StringComparison.Ordinal)).Order(StringComparer.Ordinal),
            Names(query.Where(x => x.Name.StartsWith(payload, StringComparison.Ordinal)).ToList()).Order(StringComparer.Ordinal));
        Assert.Equal(
            names.Where(n => n.EndsWith(payload, StringComparison.Ordinal)).Order(StringComparer.Ordinal),
            Names(query.Where(x => x.Name.EndsWith(payload, StringComparison.Ordinal)).ToList()).Order(StringComparer.Ordinal));
        Assert.Equal(
            names.Where(n => n.Contains(payload, StringComparison.Ordinal)).Order(StringComparer.Ordinal),
            Names(query.Where(x => x.Name.Contains(payload, StringComparison.Ordinal)).ToList()).Order(StringComparer.Ordinal));
        Assert.Equal(names.Length, Rows(check).Count);
    }
}
