using System.Diagnostics;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum VlKind
{
    Small = 0,
    Large = 7,
}

/// <summary>A class with nothing sensitive and one value of every kind.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a2301")]
public partial class VlPlain : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(500)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
    [SpoField(3)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(4)] public Guid Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); }
    [SpoField(5)] public DateTime Seen { get => field; set => SetPropertyValue(nameof(Seen), ref field, value); }
    [SpoField(6)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(7), SpoPrecision(12, 2)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(8)] public VlKind Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
    [SpoField(9)] public byte[]? Blob { get => field; set => SetPropertyValue(nameof(Blob), ref field, value); }
}

/// <summary>A data subject with protected values, one of them searchable.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a2302"), SpoDataSubject]
public partial class VlPerson : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(200)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoGdpr] public string? Memo { get => field; set => SetPropertyValue(nameof(Memo), ref field, value); }
    [SpoField(3), SpoGdpr(Searchable = true, Normalize = SpoNormalize.TrimCaseFold)] public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }
    [SpoField(4)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a2303")]
public partial class VlMasked : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(200)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoAuditMask, SpoMaxLength(200)] public string Card { get => field; set => SetPropertyValue(nameof(Card), ref field, value); } = "";
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a2304")]
public partial class VlExcluded : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(200)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoAuditExclude, SpoMaxLength(200)] public string Pin { get => field; set => SetPropertyValue(nameof(Pin), ref field, value); } = "";
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A security-relevant class, as the security package's classes with their code hashes are.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a2305"), SpoSecurityRelevant]
public partial class VlSecret : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(200)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(200)] public string CodeHash { get => field; set => SetPropertyValue(nameof(CodeHash), ref field, value); } = "";
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A class with nothing sensitive that points at each sensitive one, so a path in a filter joins it.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-0000000a2306")]
public partial class VlNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(200)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoField(2), SpoAssociation("VlNote-Person")] public partial VlPerson? Person { get; set; }
    [SpoField(3), SpoAssociation("VlNote-Masked")] public partial VlMasked? Masked { get; set; }
    [SpoField(4), SpoAssociation("VlNote-Excluded")] public partial VlExcluded? Excluded { get; set; }
    [SpoField(5), SpoAssociation("VlNote-Secret")] public partial VlSecret? Secret { get; set; }
}

public sealed class ValueLoggingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [VlPlain.SpoMetadata, VlPerson.SpoMetadata, VlMasked.SpoMetadata, VlExcluded.SpoMetadata, VlSecret.SpoMetadata, VlNote.SpoMetadata];
}

/// <summary>
/// Parameter values on request, redacted per statement (card P1.F23.4, D-190): nothing without <c>LogParameterValues</c>; with it, strings and binary
/// values of a statement that touches anything sensitive are never shown, in events, span tags or <c>ToSqlString</c>. On every provider, with a real database.
/// </summary>
public abstract class ValueLoggingTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "MARKER-value-31c7";
    private const string Redacted = "<redacted>";

    private static readonly byte[] RootKey = [.. Enumerable.Range(33, 32).Select(i => (byte)i)];
    private static readonly Guid Token = new("0192f1aa-0000-7000-8000-00000000abcd");

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    // Every span of FrankenSPO made while it lives, under a root of its own so that tests running in parallel stay out.
    private sealed class Spans : IDisposable
    {
        private const string OwnName = "Frelis.SPO.Tests.Values";
        private static readonly ActivitySource Own = new(OwnName);
        private readonly ActivityListener listener;
        private readonly List<Activity> all = [];
        private readonly Activity? root;

        public Spans()
        {
            listener = new ActivityListener
            {
                ShouldListenTo = static source => source.Name is SpoActivities.SourceName or OwnName,
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    lock (all)
                        all.Add(activity);
                },
            };
            ActivitySource.AddActivityListener(listener);
            root = Own.StartActivity("test");
        }

        public IReadOnlyList<KeyValuePair<string, string>> Tags
        {
            get
            {
                lock (all)
                    return
                    [
                        .. all.Where(a => a.Source.Name == SpoActivities.SourceName && a.TraceId == root!.TraceId)
                            .SelectMany(static a => a.TagObjects)
                            .Select(static t => KeyValuePair.Create(t.Key, t.Value?.ToString() ?? "")),
                    ];
            }
        }

        public void Dispose()
        {
            root?.Dispose();
            listener.Dispose();
        }
    }

    private sealed class Layer(ISpoObjectSpaceFactory factory, RecordingTrace trace) : IDisposable
    {
        public RecordingTrace Trace => trace;

        public ISpoObjectSpace Space() => factory.CreateObjectSpace();

        public IReadOnlyList<SpoTraceParameter> Parameters =>
            [.. trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).SelectMany(static e => e.Command!.Parameters)];

        public IReadOnlyList<string> Values => [.. Parameters.Select(static p => p.Value ?? "")];

        public string Everything => string.Join('\n', trace.Entries.Select(static e => e.Command is null
            ? e.Message ?? ""
            : e.Command.Sql + " " + string.Join(", ", e.Command.Parameters.Select(static p => p.Name + "=" + p.Value))));

        public void Dispose() => (factory as IDisposable)?.Dispose();
    }

    private Layer Open(bool values = true)
    {
        var trace = new RecordingTrace();
        var definition = new SpoModelBuilder().AddModule<ValueLoggingModule>().UseTablePrefix("vl_")
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).UseTrace(trace).Define();
        var provider = Db.CreateProvider();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.StatementSpans = SpoStatementSpans.On;
            if (values)
                o.LogParameterValues();
        }));
        return new Layer(factory, trace);
    }

    private static Guid SeedPlain(Layer layer, string name)
    {
        using var space = layer.Space();
        var item = space.CreateObject<VlPlain>();
        (item.Name, item.Count, item.Flag, item.Token) = (name, 4242, true, Token);
        item.Seen = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        item.Day = new DateOnly(2026, 3, 4);
        (item.Amount, item.Kind, item.Blob) = (12.50m, VlKind.Large, [0xDE, 0xAD, 0xBE, 0xEF]);
        space.CommitChanges();
        return item.Id;
    }

    [ConformanceFact]
    public void WithoutTheSwitchNoValueIsAnywhere()
    {
        using var spans = new Spans();
        using var layer = Open(values: false);
        SeedPlain(layer, Marker);
        using (var space = layer.Space())
        {
            _ = space.Query<VlPlain>().Where(x => x.Name == Marker).ToList();
            _ = space.Raw<string>($"SELECT {SpoSql.Loggable(Marker)}").ToList();
            var text = space.Query<VlPlain>().Where(x => x.Name == Marker).ToSqlString();
            Assert.All(text.Parameters, p => Assert.Null(p.Value));
        }

        Assert.NotEmpty(layer.Parameters);
        Assert.All(layer.Parameters, p => Assert.Null(p.Value));
        Assert.DoesNotContain(Marker, layer.Everything, StringComparison.Ordinal);
        Assert.NotEmpty(spans.Tags);
        Assert.DoesNotContain(spans.Tags, t => t.Key.StartsWith(SpoActivities.DbQueryParameter, StringComparison.Ordinal) || t.Value.Contains(Marker, StringComparison.Ordinal));
        Assert.DoesNotContain(layer.Trace.Entries, e => e.Id == SpoTraceEvent.ParameterValuesLogged);
    }

    [ConformanceFact]
    public void AClassWithNothingSensitiveShowsItsValuesButNoBinaryAndNoLongText()
    {
        using var spans = new Spans();
        using var layer = Open();
        var longName = Marker + new string('x', 400);
        var id = SeedPlain(layer, longName);

        var insert = layer.Values;
        Assert.Contains(insert, v => v.StartsWith("'" + Marker, StringComparison.Ordinal) && v.Contains($"<cut: {longName.Length} characters>", StringComparison.Ordinal));
        Assert.Contains("4242", insert);
        Assert.Contains(Token.ToString("D"), insert);
        Assert.Contains(insert, v => v.Contains("2026-03-04", StringComparison.Ordinal) || v.Length >= 18 && v.All(char.IsAsciiDigit)); // a date, or its ticks
        Assert.Contains(insert, v => v.Contains("12.5", StringComparison.Ordinal));
        Assert.Contains(insert, v => v is "7" || v.Contains("large", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Redacted, insert); // the binary value
        Assert.DoesNotContain(insert, v => v.Contains(longName, StringComparison.Ordinal) || v.Contains("DEAD", StringComparison.OrdinalIgnoreCase));

        layer.Trace.Clear();
        using (var space = layer.Space())
        {
            var item = space.GetObjectByKey<VlPlain>(id)!;
            item.Name = "short";
            space.CommitChanges();
            _ = space.Query<VlPlain>().Where(x => x.Name == "wanted" && x.Count == 17).ToList();
        }
        Assert.Contains(id.ToString("D"), layer.Values);
        Assert.Contains("'short'", layer.Values);
        Assert.Contains("'wanted'", layer.Values);
        Assert.Contains("17", layer.Values);
        Assert.Contains(spans.Tags, t => t.Key.StartsWith(SpoActivities.DbQueryParameter, StringComparison.Ordinal) && t.Value == "'wanted'");
        Assert.DoesNotContain(spans.Tags, t => t.Value.Contains(longName, StringComparison.Ordinal));
    }

    public enum Kind
    {
        Protected,
        AuditMasked,
        AuditExcluded,
        SecuritySecret,
    }

    // A row of the sensitive class of a kind, with the marker in every text; and a note pointing at it.
    private static (Guid Row, Guid Note) SeedSensitive(Layer layer, Kind kind)
    {
        using var space = layer.Space();
        var note = space.CreateObject<VlNote>();
        note.Label = "label";
        Guid row;
        switch (kind)
        {
            case Kind.Protected:
                var person = space.CreateObject<VlPerson>();
                (person.Title, person.Memo, person.Email, person.Number, note.Person) = (Marker + "-title", Marker + "-memo", Marker + "@example.test", 4242, person);
                row = person.Id;
                break;
            case Kind.AuditMasked:
                var masked = space.CreateObject<VlMasked>();
                (masked.Title, masked.Card, masked.Number, note.Masked) = (Marker + "-title", Marker + "-card", 4242, masked);
                row = masked.Id;
                break;
            case Kind.AuditExcluded:
                var excluded = space.CreateObject<VlExcluded>();
                (excluded.Title, excluded.Pin, excluded.Number, note.Excluded) = (Marker + "-title", Marker + "-pin", 4242, excluded);
                row = excluded.Id;
                break;
            default:
                var secret = space.CreateObject<VlSecret>();
                (secret.Title, secret.CodeHash, secret.Number, note.Secret) = (Marker + "-title", Marker + "-hash", 4242, secret);
                row = secret.Id;
                break;
        }
        space.CommitChanges();
        return (row, note.Id);
    }

    private static void UseSensitive(ISpoObjectSpace space, Kind kind, Guid row)
    {
        var wanted = Marker + "-wanted";
        switch (kind)
        {
            case Kind.Protected:
                var person = space.GetObjectByKey<VlPerson>(row)!;
                (person.Title, person.Memo, person.Email, person.Number) = (Marker + "-new", Marker + "-new-memo", Marker + "-new@example.test", 4343);
                space.CommitChanges();
                var email = Marker + "-new@example.test";
                Assert.Single(space.Query<VlPerson>().Where(x => x.Email == email).ToList());
                _ = space.Query<VlPerson>().Where(x => x.Title == wanted && x.Number == 17).ToList();
                break;
            case Kind.AuditMasked:
                var masked = space.GetObjectByKey<VlMasked>(row)!;
                (masked.Card, masked.Number) = (Marker + "-new", 4343);
                space.CommitChanges();
                _ = space.Query<VlMasked>().Where(x => x.Title == wanted && x.Number == 17).ToList();
                break;
            case Kind.AuditExcluded:
                var excluded = space.GetObjectByKey<VlExcluded>(row)!;
                (excluded.Pin, excluded.Number) = (Marker + "-new", 4343);
                space.CommitChanges();
                _ = space.Query<VlExcluded>().Where(x => x.Title == wanted && x.Number == 17).ToList();
                break;
            default:
                var secret = space.GetObjectByKey<VlSecret>(row)!;
                (secret.CodeHash, secret.Number) = (Marker + "-new", 4343);
                space.CommitChanges();
                _ = space.Query<VlSecret>().Where(x => x.Title == wanted && x.Number == 17).ToList();
                break;
        }
    }

    private static IQueryable<VlNote> Joined(ISpoObjectSpace space, Kind kind)
    {
        var wanted = Marker + "-wanted";
        var notes = space.Query<VlNote>().Where(x => x.Label != wanted);
        return kind switch
        {
            Kind.Protected => notes.Where(x => x.Person!.Title == wanted && x.Person!.Number == 17),
            Kind.AuditMasked => notes.Where(x => x.Masked!.Title == wanted && x.Masked!.Number == 17),
            Kind.AuditExcluded => notes.Where(x => x.Excluded!.Title == wanted && x.Excluded!.Number == 17),
            _ => notes.Where(x => x.Secret!.Title == wanted && x.Secret!.Number == 17),
        };
    }

    private static void AssertNoMarker(Layer layer, Spans spans)
    {
        Assert.DoesNotContain(Marker, layer.Everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(spans.Tags, t => t.Value.Contains(Marker, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Redacted, layer.Values);
        Assert.Contains(spans.Tags, t => t.Key.StartsWith(SpoActivities.DbQueryParameter, StringComparison.Ordinal) && t.Value == Redacted);
    }

    [ConformanceTheory]
    [InlineData(Kind.Protected)]
    [InlineData(Kind.AuditMasked)]
    [InlineData(Kind.AuditExcluded)]
    [InlineData(Kind.SecuritySecret)]
    public void AStatementOfASensitiveClassShowsNoTextAndStillShowsItsNumbers(Kind kind)
    {
        using var spans = new Spans();
        using var layer = Open();

        var (row, _) = SeedSensitive(layer, kind);
        Assert.Contains("4242", layer.Values);
        using (var space = layer.Space())
            UseSensitive(space, kind, row);

        Assert.Contains("4343", layer.Values);
        Assert.Contains("17", layer.Values);
        Assert.Contains(row.ToString("D"), layer.Values);
        AssertNoMarker(layer, spans);
    }

    [ConformanceTheory]
    [InlineData(Kind.Protected)]
    [InlineData(Kind.AuditMasked)]
    [InlineData(Kind.AuditExcluded)]
    [InlineData(Kind.SecuritySecret)]
    public void AStatementThatJoinsASensitiveClassShowsNoText(Kind kind)
    {
        using var spans = new Spans();
        using var layer = Open();
        SeedSensitive(layer, kind);
        layer.Trace.Clear();

        using (var space = layer.Space())
        {
            _ = Joined(space, kind).ToList();
            var text = Joined(space, kind).ToSqlString(includeValues: true);
            Assert.Contains(text.Parameters, p => p.Value == Redacted);
            Assert.Contains(text.Parameters, p => p.Value == "17");
            Assert.DoesNotContain(text.Parameters, p => p.Value!.Contains(Marker, StringComparison.Ordinal));
        }

        Assert.Contains("17", layer.Values);
        AssertNoMarker(layer, spans);
    }

    [ConformanceFact]
    public void ARawValueIsRedactedUnlessTheCallerMadeItLoggable()
    {
        using var spans = new Spans();
        using var layer = Open();
        SeedPlain(layer, "seed");
        layer.Trace.Clear();
        var hidden = Marker + "-hidden";
        var blob = new byte[] { 0xDE, 0xAD };

        using (var space = layer.Space())
        {
            Assert.Equal([hidden], space.Raw<string>($"SELECT {hidden}").ToList());
            Assert.Equal(918273, space.Raw<int>($"SELECT {918273}").FirstOrDefault());
            Assert.Equal(hidden, space.Raw<string>("SELECT @password", new SpoSqlParameters().Add("password", hidden)).FirstOrDefault());
        }
        Assert.Equal(3, layer.Values.Count);
        Assert.All(layer.Values, v => Assert.Equal(Redacted, v));
        Assert.DoesNotContain(Marker, layer.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain(spans.Tags, t => t.Value.Contains(Marker, StringComparison.Ordinal) || t.Value == "918273");

        layer.Trace.Clear();
        using (var space = layer.Space())
        {
            _ = space.Raw<string>($"SELECT {SpoSql.Loggable("shown-one")}").ToList();
            _ = space.Raw<string>("SELECT @a", new SpoSqlParameters().Add("a", SpoSql.Loggable("shown-two"))).ToList();
            _ = space.Raw<int>($"SELECT {SpoSql.Loggable(918273)}").FirstOrDefault();
            _ = space.Raw<Guid>($"SELECT {SpoSql.Loggable(Token)}").FirstOrDefault();
            _ = space.Raw<byte[]>($"SELECT {SpoSql.Loggable(blob)}").FirstOrDefault();
            var table = SpoSql.Table<VlPlain>();
            var name = SpoSql.Column<VlPlain>(x => x.Name);
            Assert.Equal(1, space.ExecuteSql($"UPDATE {table} SET {name} = {hidden} WHERE {name} = {SpoSql.Loggable("seed")}"));
        }
        Assert.Equal(["'shown-one'", "'shown-two'", "918273", Token.ToString("D"), Redacted, Redacted, "'seed'"], layer.Values);
        Assert.DoesNotContain(Marker, layer.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain(spans.Tags, t => t.Value.Contains(Marker, StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void TheStartupWarningIsSaidOnceForTheLayer()
    {
        using var layer = Open();
        for (var i = 0; i < 3; i++)
        {
            using var space = layer.Space();
            _ = space.Query<VlPlain>().ToList();
        }

        var warning = Assert.Single(layer.Trace.Entries, e => e.Id == SpoTraceEvent.ParameterValuesLogged);
        Assert.Contains("parameter values", warning.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void ToSqlStringGivesValuesOnlyWithTheSwitch()
    {
        using (var off = Open(values: false))
        {
            using var space = off.Space();
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<VlPlain>().Where(x => x.Name == Marker).ToSqlString(includeValues: true));
            Assert.Equal(SpoObjectSpaceException.ParameterValuesNotEnabled, error.Code);
            Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
        }

        using var layer = Open();
        using var on = layer.Space();
        var query = on.Query<VlPlain>().Where(x => x.Name == "wanted" && x.Count == 17);
        var shown = query.ToSqlString(includeValues: true);
        Assert.Contains(shown.Parameters, p => p.Value == "'wanted'");
        Assert.Contains(shown.Parameters, p => p.Value == "17");
        Assert.DoesNotContain("wanted", shown.Text, StringComparison.Ordinal);
        Assert.All(query.ToSqlString().Parameters, p => Assert.Null(p.Value));
        Assert.All(query.ToSqlString(includeValues: false).Parameters, p => Assert.Null(p.Value));

        var email = Marker + "@example.test";
        var title = Marker + "-title";
        var sensitive = on.Query<VlPerson>().Where(x => x.Title == title && x.Email == email).ToSqlString(includeValues: true);
        Assert.NotEmpty(sensitive.Parameters);
        Assert.DoesNotContain(sensitive.Parameters, p => p.Value!.Contains(Marker, StringComparison.OrdinalIgnoreCase));
    }
}
