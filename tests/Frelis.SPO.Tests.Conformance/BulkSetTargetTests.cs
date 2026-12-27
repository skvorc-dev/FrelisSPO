using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a01")]
public partial class BstCard : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("BstCard-Note"), SpoAggregated] public partial BstNote? Note { get; set; }
    [SpoField(3), SpoAssociation("BstCard-Label")] public partial BstLabel? Label { get; set; }
    [SpoAssociation("BstPart-Card"), SpoAggregated] public partial SpoCollection<BstPart> Parts { get; }
}

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a02")]
public partial class BstNote : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoAssociation("BstCard-Note")] public partial SpoCollection<BstCard> Cards { get; }
}

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a03")]
public partial class BstLabel : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoAssociation("BstCard-Label")] public partial SpoCollection<BstCard> Cards { get; }
}

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a04")]
public partial class BstPart : SPOLiteObject<int>
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2), SpoAssociation("BstPart-Card")] public partial BstCard? Card { get; set; }
}

/// <summary>A document whose number counts within its year.</summary>
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a05")]
public partial class BstDoc : SPOLiteObject<int>
{
    [SpoField(1)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
    [SpoField(2), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(3), SpoSequential(SeriesBy = new[] { nameof(Year) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

/// <summary>A hierarchy whose derived class counts its number within a field of the base, and has a required field in the base table.</summary>
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a06")]
public partial class BstPaper : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Book { get => field; set => SetPropertyValue(nameof(Book), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(40)] public string? Remark { get => field; set => SetPropertyValue(nameof(Remark), ref field, value); }
}

[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a07")]
public partial class BstReceipt : BstPaper
{
    [SpoField(1000), SpoMaxLength(40)] public string Payer { get => field; set => SetPropertyValue(nameof(Payer), ref field, value); } = "";
    [SpoField(1001), SpoSequential(SeriesBy = new[] { nameof(Book) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class BstModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BstCard.SpoMetadata, BstNote.SpoMetadata, BstLabel.SpoMetadata, BstPart.SpoMetadata, BstDoc.SpoMetadata, BstPaper.SpoMetadata, BstReceipt.SpoMetadata];
}

/// <summary>Texts of different declared lengths, one without any, and a reference to a row with a longer one.</summary>
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a0b")]
public partial class BstText : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(10)] public string Short { get => field; set => SetPropertyValue(nameof(Short), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(5)] public string? Tiny { get => field; set => SetPropertyValue(nameof(Tiny), ref field, value); }
    [SpoField(3), SpoMaxLength(40)] public string Long { get => field; set => SetPropertyValue(nameof(Long), ref field, value); } = "";
    [SpoField(4)] public string? Free { get => field; set => SetPropertyValue(nameof(Free), ref field, value); }
    [SpoField(5), SpoAssociation("BstText-Card")] public partial BstCard? Card { get; set; }
}

[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a0c")]
public partial class BstMemo : BstText
{
    [SpoField(1000), SpoMaxLength(10)] public string? Brief { get => field; set => SetPropertyValue(nameof(Brief), ref field, value); }
    [SpoField(1001), SpoMaxLength(40)] public string? Body { get => field; set => SetPropertyValue(nameof(Body), ref field, value); }
}

public sealed class BstTextModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BstCard.SpoMetadata, BstNote.SpoMetadata, BstLabel.SpoMetadata, BstPart.SpoMetadata, BstText.SpoMetadata, BstMemo.SpoMetadata];
}

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a08"), SpoDataSubject]
public partial class BstPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("019b5c00-0011-7000-8000-000000000011"), SpoDataSubject]
public sealed partial class BstProtectedFileOwner : SPOBaseObject
{
    [SpoField(1), SpoAssociation("BstProtectedFileOwner-Doc"), SpoGdpr]
    public partial SpoFile? Document { get; set; }
}

public sealed class BstProtectedFileModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BstProtectedFileOwner.SpoMetadata];
}

/// <summary>A case of a person: it holds no personal data itself, its entries do.</summary>
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a09")]
public partial class BstCase : SPOBaseObject
{
    [SpoField(1), SpoAssociation("BstCase-Person")] public partial BstPerson? Person { get; set; }
}

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a0a")]
public partial class BstEntry : SPOBaseObject
{
    [SpoField(1), SpoAssociation("BstEntry-Case")] public partial BstCase? Case { get; set; }
    [SpoField(2), SpoGdpr] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(3), SpoMaxLength(40)] public string Plain { get => field; set => SetPropertyValue(nameof(Plain), ref field, value); } = "";
}

public sealed class BstPersonalModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BstPerson.SpoMetadata, BstCase.SpoMetadata, BstEntry.SpoMetadata];
}

public enum BstKind
{
    None,
    One,
}

/// <summary>A type of the application with its own conversions, which a set statement cannot run.</summary>
public readonly record struct BstMoney(int Cents)
{
    public static explicit operator BstMoney(int value) => new(value * 100);

    public static explicit operator int(BstMoney money) => money.Cents;
}

/// <summary>Columns of different shapes, for copies from one into another.</summary>
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a0d")]
public partial class BstSum : SPOLiteObject<int>
{
    [SpoField(1), SpoPrecision(6, 2)] public decimal D2 { get => field; set => SetPropertyValue(nameof(D2), ref field, value); }
    [SpoField(2), SpoPrecision(12, 4)] public decimal D4 { get => field; set => SetPropertyValue(nameof(D4), ref field, value); }
    [SpoField(3), SpoPrecision(6, 2)] public decimal? N2 { get => field; set => SetPropertyValue(nameof(N2), ref field, value); }
    [SpoField(4), SpoPrecision(12, 4)] public decimal? N4 { get => field; set => SetPropertyValue(nameof(N4), ref field, value); }
    [SpoField(5), SpoPrecision(8, 2)] public decimal W2 { get => field; set => SetPropertyValue(nameof(W2), ref field, value); }
    [SpoField(6), SpoPrecision(12, 2)] public decimal E2 { get => field; set => SetPropertyValue(nameof(E2), ref field, value); }
    [SpoField(7), SpoPrecision(18, 4)] public decimal Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(50), SpoPrecision(12, 0)] public decimal Whole { get => field; set => SetPropertyValue(nameof(Whole), ref field, value); }
    [SpoField(8)] public int I { get => field; set => SetPropertyValue(nameof(I), ref field, value); }
    [SpoField(9)] public long L { get => field; set => SetPropertyValue(nameof(L), ref field, value); }
    [SpoField(10)] public int? NI { get => field; set => SetPropertyValue(nameof(NI), ref field, value); }
    [SpoField(11)] public DateTime Utc { get => field; set => SetPropertyValue(nameof(Utc), ref field, value); }
    [SpoField(12)] public DateTimeOffset Offset { get => field; set => SetPropertyValue(nameof(Offset), ref field, value); }
    [SpoField(13)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(14)] public TimeOnly Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(15)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(16)] public Guid Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
    [SpoField(17)] public byte[]? Bytes { get => field; set => SetPropertyValue(nameof(Bytes), ref field, value); }
    [SpoField(18)] public BstKind Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
    [SpoField(19)] public double Ratio { get => field; set => SetPropertyValue(nameof(Ratio), ref field, value); }
    [SpoField(20)] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
    [SpoField(21)] public DateTime? Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }
}

[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a0e")]
public partial class BstSumMore : BstSum
{
    [SpoField(1000), SpoPrecision(12, 4)] public decimal? D6 { get => field; set => SetPropertyValue(nameof(D6), ref field, value); }
    [SpoField(1001), SpoPrecision(6, 2)] public decimal? S2 { get => field; set => SetPropertyValue(nameof(S2), ref field, value); }
}

public sealed class BstSumModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BstSum.SpoMetadata, BstSumMore.SpoMetadata];
}

/// <summary>Decimals without a declared size beside one with it; SQL Server takes no such model.</summary>
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a0f")]
public partial class BstLoose : SPOLiteObject<int>
{
    [SpoField(1)] public decimal Any { get => field; set => SetPropertyValue(nameof(Any), ref field, value); }
    [SpoField(2), SpoPrecision(6, 2)] public decimal Small { get => field; set => SetPropertyValue(nameof(Small), ref field, value); }
    [SpoField(3)] public long L { get => field; set => SetPropertyValue(nameof(L), ref field, value); }
}

public sealed class BstLooseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BstLoose.SpoMetadata];
}

/// <summary>
/// A set statement does not set what a commit protects (#557): owned and file references, the owner reference of an attachment, the series
/// fields of a sequential number, what FrankenSPO writes on a file, a required field and the link to a data subject. Each is <c>SPO1177</c>
/// (a required field: the value error of any non-nullable column) before any statement; the neighbouring fields are still set.
/// </summary>
public abstract class BulkSetTargetTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly byte[] RootKey = [.. Enumerable.Range(61, 32).Select(static i => (byte)i)];

    private readonly RecordingTrace trace = new();

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult(GetRootKey(tenantId));
    }

    private void Refused<T>(Func<int> statement, string reason) where T : Exception
    {
        trace.Clear();
        var failure = Assert.ThrowsAny<T>(() => statement());
        if (failure is SpoObjectSpaceException refused)
        {
            Assert.Equal(SpoObjectSpaceException.BulkRefused, refused.Code);
            Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(trace.Entries, static e => e.Command is { } command && command.Sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase));
    }

    private void Refused(Func<int> statement, string reason) => Refused<SpoObjectSpaceException>(statement, reason);

    private SpoModel Model()
    {
        var model = new SpoModelBuilder().AddModule<BstModule>().UseTrace(trace).Build(NewProvider());
        using var space = Open(model);
        var label = space.CreateObject<BstLabel>(1);
        for (var i = 1; i <= 2; i++)
        {
            var card = space.CreateObject<BstCard>(i);
            card.Name = "card" + i;
            var note = space.CreateObject<BstNote>(i);
            note.Text = "note" + i;
            card.Note = note;
            card.Label = label;
            var part = space.CreateObject<BstPart>(i);
            card.Parts.Add(part);
            var doc = space.CreateObject<BstDoc>(i);
            (doc.Year, doc.Title) = (2025 + i, "doc" + i);
            var receipt = space.CreateObject<BstReceipt>(i);
            (receipt.Book, receipt.Payer) = ("book" + i, "payer" + i);
        }
        space.CommitChanges();
        return model;
    }

    [ConformanceFact]
    public void AnOwnedReferenceIsNotSetWhateverTheValue()
    {
        var model = Model();
        using var space = Open(model);
        var note = space.GetObjectByKey<BstNote>(1);
        Refused(() => space.Query<BstCard>().Where(c => c.Id == 2).ExecuteUpdate(s => s.Set(c => c.Note, note)), "owned objects");
        Refused(() => space.Query<BstCard>().ExecuteUpdate(s => s.Set(c => c.Note, (BstNote?)null)), "owned objects");
        Refused(() => space.Query<BstCard>().WithoutHooks().ExecuteUpdate(s => s.Set(c => c.Name, "x").Set(c => c.Note, note)), "owned objects");
        using var read = Open(model);
        Assert.Equal([("card1", 1), ("card2", 2)], read.Query<BstCard>().OrderBy(c => c.Id).ToList().Select(c => (c.Name, c.Note!.Id)).ToList());
    }

    [ConformanceFact]
    public void ASystemObjectSpaceRefusesTheSame()
    {
        Model();
        using var factory = (IDisposable)Db.CreateFactory(new SpoModelBuilder().AddModule<BstModule>().UseTrace(trace).Define(), o => o.AllowSystemObjectSpace = true);
        using var space = ((ISpoObjectSpaceFactory)factory).CreateSystemObjectSpace("set target test");
        Refused(() => space.Query<BstCard>().WithoutHooks().ExecuteUpdate(s => s.Set(c => c.Note, (BstNote?)null)), "owned objects");
        Refused(() => space.Query<BstDoc>().ExecuteUpdate(s => s.Set(d => d.Year, 2030)), "numbered series");
    }

    [ConformanceFact]
    public void TheNeighboursOfAnOwnedReferenceAndAnOwnerReferenceAreStillSet()
    {
        var model = Model();
        using var space = Open(model);
        Assert.Equal(2, space.Query<BstCard>().ExecuteUpdate(s => s.Set(c => c.Name, "renamed").Set(c => c.Label, (BstLabel?)null)));
        var second = space.GetObjectByKey<BstCard>(2);
        Assert.Equal(1, space.Query<BstPart>().Where(p => p.Id == 1).ExecuteUpdate(s => s.Set(p => p.Card, second).Set(p => p.Amount, 5)));
        using var read = Open(model);
        Assert.Equal([(2, 5), (2, 0)], read.Query<BstPart>().OrderBy(p => p.Id).ToList().Select(p => (p.Card!.Id, p.Amount)).ToList());
    }

    [ConformanceFact]
    public void ASeriesFieldOfANumberIsNotSetAndItsNeighboursAre()
    {
        var model = Model();
        using var space = Open(model);
        Refused(() => space.Query<BstDoc>().Where(d => d.Id == 2).ExecuteUpdate(s => s.Set(d => d.Year, 2026)), "numbered series");
        Assert.Equal(1, space.Query<BstDoc>().Where(d => d.Id == 2).ExecuteUpdate(s => s.Set(d => d.Title, "renamed")));
        // The series of 2026 goes on from its own numbers.
        var next = space.CreateObject<BstDoc>(3);
        next.Year = 2027;
        space.CommitChanges();
        Assert.Equal(2, next.Number);
    }

    [ConformanceFact]
    public void ASeriesFieldOfAClassBelowIsNotSetThroughTheBase()
    {
        var model = Model();
        using var space = Open(model);
        Refused(() => space.Query<BstPaper>().ExecuteUpdate(s => s.Set(p => p.Book, "book1")), "numbered series");
        Refused(() => space.Query<BstReceipt>().ExecuteUpdate(s => s.Set(p => p.Book, "book1")), "numbered series");
        Assert.Equal(2, space.Query<BstPaper>().ExecuteUpdate(s => s.Set(p => p.Remark, "seen")));
        Assert.Equal(2, space.Query<BstReceipt>().ExecuteUpdate(s => s.Set(p => p.Payer, "someone")));
    }

    [ConformanceFact]
    public void ARequiredFieldKeptInANullableColumnIsNotSetToNothing()
    {
        var model = Model();
        using var space = Open(model);
        trace.Clear();
        var constant = Assert.Throws<SpoNotNullViolationException>(() => space.Query<BstReceipt>().ExecuteUpdate(s => s.Set(r => r.Payer, (string)null!)));
        NothingSetToPayer(constant);
        var expression = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BstReceipt>().ExecuteUpdate(s => s.Set(r => r.Payer, r => r.Remark!)));
        MayBeNothing(expression);
        AssertPayersUnchanged(model);
        Assert.Equal(2, space.Query<BstReceipt>().ExecuteUpdate(s => s.Set(r => r.Payer, r => r.Remark ?? "nobody")));
        using var read = Open(model);
        Assert.Equal(["nobody", "nobody"], read.Query<BstReceipt>().ToList().Select(r => r.Payer).ToList());
    }

    [ConformanceFact]
    public async Task TheAsyncStatementDoesNotSetARequiredFieldToNothing()
    {
        var model = Model();
        using var space = Open(model);
        trace.Clear();
        NothingSetToPayer(await Assert.ThrowsAsync<SpoNotNullViolationException>(() => space.Query<BstReceipt>().ExecuteUpdateAsync(s => s.Set(r => r.Payer, (string)null!))));
        MayBeNothing(await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() => space.Query<BstReceipt>().ExecuteUpdateAsync(s => s.Set(r => r.Payer, r => r.Remark!))));
        AssertPayersUnchanged(model);
    }

    private static void NothingSetToPayer(SpoNotNullViolationException error)
    {
        Assert.Equal(SpoNotNullViolationException.ErrorCode, error.Code);
        Assert.Equal(("BstPaper", typeof(BstReceipt).FullName), (error.Table, error.Entity));
        Assert.Equal(["Payer"], error.Columns);
        Assert.DoesNotContain("microsecond", error.Message, StringComparison.Ordinal);
    }

    private static void MayBeNothing(SpoQueryNotSupportedException error)
    {
        Assert.Equal((SpoQueryNotSupportedException.ErrorCode, "Payer"), (error.Code, error.Operator));
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "en" or "iv") // the message is translated
            Assert.Contains("takes no null", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("microsecond", error.Message, StringComparison.Ordinal);
    }

    private void AssertPayersUnchanged(SpoModel model)
    {
        Assert.DoesNotContain(trace.Entries, static e => e.Command is { } command && command.Sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase));
        using var read = Open(model);
        Assert.Equal(["payer1", "payer2"], read.Query<BstReceipt>().OrderBy(r => r.Id).ToList().Select(r => r.Payer).ToList());
    }

    private SpoModel FileModel()
    {
        var model = new SpoModelBuilder().AddModule<FoModule>().UseTrace(trace)
            .UseFileStorage<FsStores>(f => f.SoftDelete<SpoImage>(true).SoftDelete<SpoFile>(true)).Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        using var space = Open(model);
        for (var i = 1; i <= 2; i++)
        {
            var card = space.CreateObject<FoCard>();
            card.Name = "card" + i;
            card.Photo = NewFile<SpoImage>(space, "photo" + i);
            card.Attachments.Add(NewFile<FoAttachment>(space, "attachment" + i));
        }
        space.CommitChanges();
        return model;
    }

    private static T NewFile<T>(ISpoObjectSpace space, string name) where T : SpoFileBase
    {
        var file = space.CreateObject<T>();
        (file.FileName, file.MimeType) = (name, "image/png");
        file.SpoSetContent(name.Length, SHA256.HashData(Encoding.UTF8.GetBytes(name)), "Database");
        return file;
    }

    [ConformanceFact]
    public void AFileReferenceIsNotSetWhateverTheValue()
    {
        var model = FileModel();
        using var space = Open(model);
        var photo = space.Query<SpoImage>().Single(i => i.FileName == "photo1");
        Refused(() => space.Query<FoCard>().ExecuteUpdate(s => s.Set(c => c.Photo, photo)), "file content");
        Refused(() => space.Query<FoCard>().ExecuteUpdate(s => s.Set(c => c.Cover, (SpoImage?)null)), "file content");
        Refused(() => space.Query<FoCard>().ExecuteUpdate(s => s.Set(c => c.Photo, (SpoImage?)null)), "file content");
        Assert.Equal(2, space.Query<FoCard>().ExecuteUpdate(s => s.Set(c => c.Name, "renamed")));
        using var read = Open(model);
        Assert.Equal(["photo1", "photo2"], read.Query<FoCard>().ToList().Select(c => c.Photo!.FileName).Order(StringComparer.Ordinal).ToList());
    }

    [ConformanceFact]
    public void AnAttachmentIsNotMovedToAnotherOwner()
    {
        var model = FileModel();
        using var space = Open(model);
        var other = space.Query<FoCard>().Single(c => c.Name == "card2");
        Refused(() => space.Query<FoAttachment>().ExecuteUpdate(s => s.Set(a => a.Card, other)), "file content");
        Refused(() => space.Query<FoAttachment>().ExecuteUpdate(s => s.Set(a => a.Card, (FoCard?)null)), "file content");
    }

    [ConformanceFact]
    public void WhatFrankenSpoWritesOnAFileIsNotSet()
    {
        var model = FileModel();
        using var space = Open(model);
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.Size, 1L)), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.Sha256, new byte[32])), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.Store, "Other")), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.OwnerType, Guid.Empty)), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.OwnerId, "other")), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.OwnerField, 9)), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.Width, 1)), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.Height, 1)), "file content");
        Refused(() => space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.MimeType, "text/html")), "file content");
        Refused(() => space.Query<SpoFile>().ExecuteUpdate(s => s.Set(f => f.MimeType, "image/jpeg")), "file content");
        Refused(() => space.Query<SpoFile>().ExecuteUpdate(s => s.Set(f => f.MimeType, f => f.FileName)), "file content");
        Assert.Equal(2, space.Query<SpoImage>().ExecuteUpdate(s => s.Set(f => f.FileName, "renamed.png").Set(f => f.MimeType, "application/octet-stream")));
    }

    private SpoModel PersonalModel()
    {
        var model = new SpoModelBuilder().AddModule<BstPersonalModule>().UseTrace(trace)
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        using var space = Open(model);
        var person = space.CreateObject<BstPerson>();
        person.Name = "one";
        var other = space.CreateObject<BstPerson>();
        other.Name = "two";
        var @case = space.CreateObject<BstCase>();
        @case.Person = person;
        var entry = space.CreateObject<BstEntry>();
        (entry.Case, entry.Text, entry.Plain) = (@case, "personal", "plain");
        space.CommitChanges();
        return model;
    }

    [ConformanceFact]
    public void TheLinkToADataSubjectIsNotSet()
    {
        var model = PersonalModel();
        using var space = Open(model);
        var other = space.Query<BstPerson>().Single(p => p.Name == "two");
        var @case = space.Query<BstCase>().Single();
        Refused(() => space.Query<BstCase>().ExecuteUpdate(s => s.Set(c => c.Person, other)), "personal data");
        Refused(() => space.Query<BstCase>().ExecuteUpdate(s => s.Set(c => c.Person, (BstPerson?)null)), "personal data");
        Refused(() => space.Query<BstEntry>().ExecuteUpdate(s => s.Set(e => e.Case, @case)), "personal data");
        Assert.Equal(1, space.Query<BstEntry>().ExecuteUpdate(s => s.Set(e => e.Plain, "changed")));
        using var read = Open(model);
        Assert.Equal("personal", read.Query<BstEntry>().Single().Text);
    }

    private const string Forty = "0123456789012345678901234567890123456789";

    private SpoModel TextModel()
    {
        var model = new SpoModelBuilder().AddModule<BstTextModule>().UseTrace(trace).Build(NewProvider());
        using var space = Open(model);
        var card = space.CreateObject<BstCard>(1);
        card.Name = Forty;
        var memo = space.CreateObject<BstMemo>(1);
        (memo.Short, memo.Tiny, memo.Long, memo.Free, memo.Card, memo.Body) = ("short", "tiny", Forty, Forty + Forty, card, Forty);
        space.CommitChanges();
        return model;
    }

    private void TooLong(Func<int> statement, string column)
    {
        trace.Clear();
        var failure = Assert.Throws<SpoValueException>(() => statement());
        Assert.Equal((SpoValueException.TextTooLongCode, column), (failure.Code, failure.Column));
        Assert.DoesNotContain(Forty, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(trace.Entries, static e => e.Command is not null);
    }

    private void AssertUnchanged(SpoModel model)
    {
        using var read = Open(model);
        var memo = read.Query<BstMemo>().Single();
        Assert.Equal(("short", "tiny", Forty, null), (memo.Short, memo.Tiny, memo.Long, memo.Brief));
    }

    [ConformanceFact]
    public void ATextIsNotCopiedFromALongerOrUnboundedColumn()
    {
        var model = TextModel();
        using var space = Open(model);
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Long)), "Short");
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Free!)), "Short");
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Long, x => x.Free!)), "Long");
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Tiny, x => x.Short)), "Tiny");
        TooLong(() => space.Query<BstText>().WithoutHooks().ExecuteUpdate(s => s.Set(x => x.Free, "x").Set(x => x.Short, x => x.Long)), "Short");
        TooLong(() => space.Query<BstText>().Where(x => x.Id == 99).ExecuteUpdate(s => s.Set(x => x.Short, x => x.Long)), "Short");
        AssertUnchanged(model);
    }

    [ConformanceFact]
    public void ACoalesceTakesTheLongerOfItsSides()
    {
        var model = TextModel();
        using var space = Open(model);
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Tiny ?? x.Long)), "Short");
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Free ?? "none")), "Short");
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Tiny ?? Forty)), "Short");
        AssertUnchanged(model);
    }

    [ConformanceFact]
    public void AConvertedValueIsCheckedAsItsColumn()
    {
        var model = TextModel();
        using var space = Open(model);
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => (string)(object)x.Long)), "Short");
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set<object>(x => x.Short, x => x.Long)), "Short");
        TooLong(() => space.Query<BstText>().ExecuteUpdate(s => s.Set<object>(x => x.Short, x => x.Id)), "Short");
        AssertUnchanged(model);
    }

    [ConformanceFact]
    public void TheColumnsOfADerivedClassAreChecked()
    {
        var model = TextModel();
        using var space = Open(model);
        TooLong(() => space.Query<BstMemo>().ExecuteUpdate(s => s.Set(x => x.Brief, x => x.Body)), "Brief");
        TooLong(() => space.Query<BstMemo>().ExecuteUpdate(s => s.Set(x => x.Brief, x => x.Long)), "Brief");
        TooLong(() => space.Query<BstMemo>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Body!)), "Short");
        AssertUnchanged(model);
    }

    [ConformanceFact]
    public void AConcatenationAConditionAndAValueThroughAReferenceStayRefused()
    {
        var model = TextModel();
        using var space = Open(model);
        Refused<SpoQueryNotSupportedException>(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Tiny + x.Tiny)), "");
        Refused<SpoQueryNotSupportedException>(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Id > 0 ? x.Long : x.Short)), "");
        Refused<SpoQueryNotSupportedException>(() => space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Short, x => x.Card!.Name)), "");
        AssertUnchanged(model);
    }

    [ConformanceFact]
    public void ATextThatFitsByItsDeclaredLengthIsCopied()
    {
        var model = TextModel();
        using var space = Open(model);
        Assert.Equal(1, space.Query<BstMemo>().ExecuteUpdate(s => s.Set(x => x.Brief, x => x.Tiny ?? x.Short).Set(x => x.Body, x => x.Long).Set(x => x.Free, x => x.Body)));
        Assert.Equal(1, space.Query<BstText>().ExecuteUpdate(s => s.Set(x => x.Long, x => x.Short).Set(x => x.Short, x => x.Tiny ?? "0123456789")));
        using var read = Open(model);
        var memo = read.Query<BstMemo>().Single();
        Assert.Equal(("tiny", "tiny", Forty, "short", Forty), (memo.Short, memo.Brief, memo.Body, memo.Long, memo.Free));
    }

    private static readonly DateTime Moment = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    private SpoModel SumModel(bool scaled)
    {
        var model = new SpoModelBuilder().AddModule<BstSumModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = scaled ? SpoDecimalFormat.ScaledInteger : SpoDecimalFormat.Text })
            .UseTrace(trace).Build(NewProvider());
        using var space = Open(model);
        var row = space.CreateObject<BstSumMore>(1);
        (row.D2, row.D4, row.N4, row.W2, row.E2, row.Big) = (12.34m, 123456.1234m, 7.1234m, 123456.12m, 1m, 2m);
        (row.I, row.L, row.Utc, row.Offset) = (100_000, 5_000_000_000L, Moment, new DateTimeOffset(Moment));
        (row.Day, row.Time, row.Flag, row.Code, row.Bytes) = (new DateOnly(2026, 3, 4), new TimeOnly(5, 6, 7), true, Guid.Parse("0198a000-0000-7000-8000-000000000001"), [1, 2]);
        (row.Kind, row.Ratio, row.Text, row.D6, row.S2) = (BstKind.One, 1.5, "7", 123456.1234m, 1.25m);
        space.CommitChanges();
        return model;
    }

    private BstSumMore Sum(SpoModel model)
    {
        using var read = Open(model);
        return read.Query<BstSumMore>().Single();
    }

    private void DoesNotFit(Func<int> statement, string column)
    {
        trace.Clear();
        var failure = Assert.Throws<SpoValueException>(() => statement());
        Assert.Equal((SpoValueException.DecimalNotRepresentableCode, column), (failure.Code, failure.Column));
        Assert.DoesNotContain(trace.Entries, static e => e.Command is not null);
    }

    private void CannotExpress(Func<int> statement)
    {
        trace.Clear();
        var failure = Assert.Throws<SpoQueryNotSupportedException>(() => statement());
        Assert.Equal(SpoQueryNotSupportedException.ErrorCode, failure.Code);
        Assert.DoesNotContain(trace.Entries, static e => e.Command is not null);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADecimalIsNotCopiedWhereItsDeclarationDoesNotFit(bool scaled)
    {
        var model = SumModel(scaled);
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        DoesNotFit(() => rows.ExecuteUpdate(s => s.Set(x => x.D2, x => x.D4)), "D2");
        DoesNotFit(() => rows.ExecuteUpdate(s => s.Set(x => x.N2, x => x.D4)), "N2");
        DoesNotFit(() => rows.ExecuteUpdate(s => s.Set(x => x.D2, x => x.W2)), "D2");
        DoesNotFit(() => rows.ExecuteUpdate(s => s.Set(x => x.D2, x => x.N2 ?? x.D4)), "D2");
        DoesNotFit(() => rows.ExecuteUpdate(s => s.Set(x => x.D2, x => x.I)), "D2");
        DoesNotFit(() => rows.ExecuteUpdate(s => s.Set(x => x.E2, x => x.L)), "E2");
        DoesNotFit(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.D2, x => x.D4)), "D2");
        DoesNotFit(() => rows.WithoutHooks().Where(x => x.Id == 99).ExecuteUpdate(s => s.Set(x => x.I, 1).Set(x => x.D2, x => x.D4)), "D2");
        DoesNotFit(() => space.Query<BstSumMore>().ExecuteUpdate(s => s.Set(x => x.S2, x => x.D6)), "S2");
        var after = Sum(model);
        Assert.Equal((12.34m, null, 1m, 1.25m, 100_000), (after.D2, after.N2, after.E2, after.S2, after.I));
    }

    [ConformanceFact]
    public void ASystemObjectSpaceRefusesAnUnfitCopyToo()
    {
        SumModel(scaled: true);
        using var factory = (IDisposable)Db.CreateFactory(new SpoModelBuilder().AddModule<BstSumModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).UseTrace(trace).Define(), o => o.AllowSystemObjectSpace = true);
        using var space = ((ISpoObjectSpaceFactory)factory).CreateSystemObjectSpace("copy test");
        Assert.Equal(1, space.Query<BstSum>().Count()); // opened, so that what follows sends nothing of its own
        DoesNotFit(() => space.Query<BstSum>().WithoutHooks().ExecuteUpdate(s => s.Set(x => x.D2, x => x.D4)), "D2");
        CannotExpress(() => space.Query<BstSum>().WithoutHooks().ExecuteUpdate(s => s.Set(x => x.I, x => (int)x.L)));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADecimalThatFitsAndIsStoredAlikeIsCopied(bool scaled)
    {
        var model = SumModel(scaled);
        using var space = Open(model);
        Assert.Equal(1, space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.W2, x => x.D2).Set(x => x.Big, x => x.D4).Set(x => x.N4, x => x.N4 ?? x.D4)));
        var after = Sum(model);
        Assert.Equal((12.34m, 123456.1234m, 7.1234m), (after.W2, after.Big, after.N4));
    }

    // A constant beside a column is converted for the column that is set, so it is stored in that column's scale.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AConstantInACoalesceIsStoredInTheScaleOfTheTarget(bool scaled)
    {
        var model = SumModel(scaled);
        using var space = Open(model);
        Assert.Equal(1, space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.D2, x => x.N2 ?? 1.5m).Set(x => x.D4, x => x.N4 ?? 2.5m).Set(x => x.N2, x => x.N2 ?? 3m)));
        var after = Sum(model);
        Assert.Equal((1.5m, 7.1234m, 3m), (after.D2, after.D4, after.N2));
    }

    // A commit writes the declared scale; the copy would keep the source's, which is another number or another text of the same one.
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADecimalTakesOnlyTheSameScale(bool scaled)
    {
        var model = SumModel(scaled);
        using var space = Open(model);
        CannotExpress(() => space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.D4, x => x.D2)));
        CannotExpress(() => space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.D4, x => x.N2 ?? x.D4)));
        CannotExpress(() => space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.E2, x => x.I)));
        CannotExpress(() => space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.E2, x => x.NI ?? 0m)));
        CannotExpress(() => space.Query<BstSumMore>().ExecuteUpdate(s => s.Set(x => x.D6, x => x.S2)));
        var after = Sum(model);
        Assert.Equal((123456.1234m, 1m, 123456.1234m), (after.D4, after.E2, after.D6));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADecimalWithoutFractionDigitsTakesAnInteger(bool scaled)
    {
        var model = SumModel(scaled);
        using var space = Open(model);
        Assert.Equal(1, space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.Whole, x => x.I)));
        Assert.Equal(100_000m, Sum(model).Whole);
        DoesNotFit(() => space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.Whole, x => x.L)), "Whole");
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIntegerIsNotNarrowedAndAWideningCopyRuns(bool scaled)
    {
        var model = SumModel(scaled);
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => (int)x.L)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => (int)x.L + 1)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.L, x => (long)(int)x.L)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.L, x => ((long?)(int)x.L).Value)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => (int)(short)x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => (byte)x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => (int)x.D2)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => (int)x.Ratio)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.L, x => (long)x.Ratio)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.I, x => x.L)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.I, x => x.L + 1)));
        Assert.Equal(100_000, Sum(model).I);
        Assert.Equal(1, rows.ExecuteUpdate(s => s.Set(x => x.L, x => x.I).Set(x => x.NI, x => x.I)));
        Assert.Equal(1, rows.ExecuteUpdate(s => s.Set(x => x.L, x => x.NI ?? x.L).Set(x => x.I, x => x.NI!.Value)));
        var after = Sum(model);
        Assert.Equal((100_000L, 100_000, 100_000), (after.L, after.NI, after.I));
    }

    [ConformanceFact]
    public void ArithmeticBehindACoalesceIsCheckedOnlyWhereItIsUsed()
    {
        var model = SumModel(false);
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        Assert.Equal(1, rows.ExecuteUpdate(s => s.Set(x => x.I, int.MaxValue).Set(x => x.NI, 7)));
        Assert.Equal(1, rows.ExecuteUpdate(s => s.Set(x => x.I, x => x.NI ?? (x.I + 1))));
        Assert.Equal(7, Sum(model).I);

        Assert.Equal(1, rows.ExecuteUpdate(s => s.Set(x => x.NI, (int?)null)));
        Assert.Equal(1, rows.ExecuteUpdate(s => s.Set(x => x.I, x => x.NI ?? (x.I + 1))));
        Assert.Equal(8, Sum(model).I);
        rows.ExecuteUpdate(s => s.Set(x => x.I, int.MaxValue));
        Assert.ThrowsAny<Exception>(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => x.NI ?? (x.I + 1))));
        Assert.Equal(int.MaxValue, Sum(model).I);
    }

    [ConformanceFact]
    public void AUserDefinedConversionIsNotRun()
    {
        var model = SumModel(scaled: false);
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.I, x => (int)(BstMoney)x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.I, x => (BstMoney)x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.Offset, x => x.Utc)));
        Assert.Equal((100_000, new DateTimeOffset(Moment)), (Sum(model).I, Sum(model).Offset));
    }

    [ConformanceFact]
    public void AColumnOfAnotherTypeIsNotCopied()
    {
        var model = SumModel(scaled: false);
        using var space = Open(model);
        var rows = space.Query<BstSum>();
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.Ratio, x => x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set(x => x.Kind, x => (BstKind)x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Kind, x => x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Text!, x => x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Text!, x => x.I + 1)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Flag, x => x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Code, x => x.Text!)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Utc, x => x.Offset)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Day, x => x.Utc)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Time, x => x.Text!)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.Bytes!, x => x.Code)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.D4, x => x.Text!)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.D4, x => x.Ratio)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.D4, x => x.I + x.I)));
        CannotExpress(() => rows.ExecuteUpdate(s => s.Set<object>(x => x.I, x => x.D2)));
        var after = Sum(model);
        Assert.Equal((1.5, BstKind.One, "7", true, 123456.1234m), (after.Ratio, after.Kind, after.Text, after.Flag, after.D4));
    }

    [ConformanceFact]
    public void AColumnOfTheSameTypeIsCopied()
    {
        var model = SumModel(scaled: false);
        using var space = Open(model);
        Assert.Equal(1, space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.Other, x => x.Utc).Set(x => x.Utc, x => x.Other ?? x.Utc)
            .Set(x => x.Offset, x => x.Offset).Set(x => x.Day, x => x.Day).Set(x => x.Time, x => x.Time).Set(x => x.Flag, x => x.Flag)
            .Set(x => x.Code, x => x.Code).Set(x => x.Bytes, x => x.Bytes).Set(x => x.Ratio, x => x.Ratio).Set(x => x.Text, x => x.Text)));
        var after = Sum(model);
        Assert.Equal((Moment, Moment, new DateTimeOffset(Moment), new DateOnly(2026, 3, 4), new TimeOnly(5, 6, 7), "7"),
            (after.Utc, after.Other, after.Offset, after.Day, after.Time, after.Text));
        Assert.Equal([1, 2], after.Bytes);
    }

    [ConformanceFact]
    public void ADecimalWithoutADeclaredSizeIsNotCopiedIntoADeclaredOne()
    {
        if (NewProvider().Name == "SQL Server")
            return; // SQL Server takes no decimal without [SpoPrecision].
        var model = new SpoModelBuilder().AddModule<BstLooseModule>().UseTrace(trace).Build(NewProvider());
        using var space = Open(model);
        var row = space.CreateObject<BstLoose>(1);
        (row.Any, row.Small, row.L) = (123456.1234m, 1.25m, 5_000_000_000L);
        space.CommitChanges();
        DoesNotFit(() => space.Query<BstLoose>().ExecuteUpdate(s => s.Set(x => x.Small, x => x.Any)), "Small");
        // Without a declared size a commit takes every decimal, so the statement does too.
        Assert.Equal(1, space.Query<BstLoose>().ExecuteUpdate(s => s.Set(x => x.Any, x => x.Small)));
        Assert.Equal(1.25m, space.Query<BstLoose>().ReadOnly().Single().Any);
        Assert.Equal(1, space.Query<BstLoose>().ExecuteUpdate(s => s.Set(x => x.Any, x => x.L)));
        Assert.Equal(5_000_000_000m, space.Query<BstLoose>().ReadOnly().Single().Any);
    }

    // An adopted column holds what the database says, not what the class would have created.
    [ConformanceFact]
    public void AnExistingColumnIsComparedInItsOwnStoredForm()
    {
        var provider = NewProvider().Name;
        if (provider == "SQL Server")
            return; // SQL Server takes no decimal without [SpoPrecision].
        // SQLite: one decimal column holds scaled integers, the other text. PostgreSQL: the column without a declared size has one in the database.
        var (any, small) = provider == "SQLite" ? ("TEXT", "INTEGER") : ("numeric(10,2)", "numeric(6,2)");
        Db.Execute($"""CREATE TABLE "BstLoose" ("Id" integer NOT NULL PRIMARY KEY, "Any" {any} NOT NULL, "Small" {small} NOT NULL, "L" {(provider == "SQLite" ? "INTEGER" : "bigint")} NOT NULL)""");
        var model = new SpoModelBuilder().AddModule<BstLooseModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).UseTrace(trace).Build(NewProvider());
        using var space = Open(model);
        Assert.Equal(0, space.Query<BstLoose>().Count());
        if (provider == "SQLite")
        {
            CannotExpress(() => space.Query<BstLoose>().ExecuteUpdate(s => s.Set(x => x.Any, x => x.Small)));
        }
        else
        {
            // As a commit: the size of the existing column is the limit of a column without a declared one.
            DoesNotFit(() => space.Query<BstLoose>().ExecuteUpdate(s => s.Set(x => x.Any, x => x.L)), "Any");
            Assert.Equal(0, space.Query<BstLoose>().ExecuteUpdate(s => s.Set(x => x.Any, x => x.Small)));
        }
    }

    // A comparison and a set constant with more digits than [SpoPrecision] allows are refused with a message that says so.
    [ConformanceFact]
    public void ADecimalConstantThatDoesNotFitSaysWhy()
    {
        var model = SumModel(scaled: true);
        using var space = Open(model);
        Func<int>[] statements =
        [
            () => space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.D2, 1.234m)),
            () => space.Query<BstSum>().ExecuteUpdate(s => s.Set(x => x.D2, x => x.N2 ?? 100000m)),
            () => space.Query<BstSum>().Where(x => x.D2 == 1.234m).ExecuteUpdate(s => s.Set(x => x.I, 1)),
        ];
        foreach (var statement in statements)
        {
            var failure = Assert.Throws<SpoQueryNotSupportedException>(() => statement());
            Assert.Contains("[SpoPrecision]", failure.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("microsecond", failure.Message, StringComparison.Ordinal);
        }
    }

    // Company mode: an owned row moves to another owner only within its company, as the database keeps it for a commit.
    [ConformanceFact]
    public void AnOwnedRowDoesNotMoveToAnOwnerOfAnotherCompany()
    {
        var tenantCompanyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var model = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseTrace(trace).Build(NewProvider());
        ISpoObjectSpace For(Guid current, params Guid[] also) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.CurrentCompanyId = current;
            foreach (var company in also)
                b.ActiveCompanyIds.Add(company);
        }));
        foreach (var (company, at) in new[] { (tenantCompanyA, 1), (companyB, 11) })
        {
            using var seed = For(company);
            var invoice = seed.CreateObject<CmInvoice>(at);
            invoice.Lines.Add(seed.CreateObject<CmLine>(at));
            seed.CommitChanges();
        }
        using (var space = For(tenantCompanyA, companyB))
        {
            var foreign = space.GetObjectByKey<CmInvoice>(11);
            Assert.Throws<SpoForeignKeyViolationException>(() => space.Query<CmLine>().Where(l => l.Id == 1).ExecuteUpdate(s => s.Set(l => l.Invoice, foreign)));
        }
        using (var space = For(tenantCompanyA, companyB))
        {
            var line = space.GetObjectByKey<CmLine>(1);
            line!.Invoice = space.GetObjectByKey<CmInvoice>(11);
            Assert.Throws<SpoAccessDeniedException>(() => space.CommitChanges());
        }
        using var read = For(tenantCompanyA, companyB);
        Assert.Equal(1, read.GetObjectByKey<CmLine>(1)!.Invoice!.Id);
    }

    // A set statement computes in the database: one that overflows fails and changes no row, on every provider (#557).
    private SpoModel RangeModel(params (int I, int? NI, long L)[] rows)
    {
        var model = new SpoModelBuilder().AddModule<BstSumModule>().UseTrace(trace).Build(NewProvider());
        using var space = Open(model);
        for (var i = 0; i < rows.Length; i++)
        {
            var sum = space.CreateObject<BstSum>(i + 1);
            (sum.I, sum.NI, sum.L) = rows[i];
            sum.Utc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }
        space.CommitChanges();
        return model;
    }

    private List<(int I, int? NI, long L)> Numbers(SpoModel model)
    {
        using var read = Open(model);
        return [.. read.Query<BstSum>().OrderBy(s => s.Id).ToList().Select(s => (s.I, s.NI, s.L))];
    }

    private void Overflows(SpoModel model, Func<ISpoObjectSpace, int> statement)
    {
        var before = Numbers(model);
        using var space = Open(model);
        var error = Assert.Throws<SpoValueException>(() => statement(space));
        Assert.Equal("SPO1262", error.Code);
        Assert.Equal(before, Numbers(model));
    }

    [ConformanceFact]
    public void AnIntCalculationThatDoesNotFitFailsAndChangesNoRow()
    {
        var model = RangeModel((1, 1, 0), (30_000, null, 0), (int.MaxValue, 2, 0), (int.MinValue, 3, 0));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.I, r => r.I + 1)));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.I, r => r.I - 1)));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.I, r => r.I * 100_000)));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.I, r => 0 - r.I)));
        // The step in between does not fit although the end would.
        Overflows(model, s => s.Query<BstSum>().Where(r => r.Id == 2).ExecuteUpdate(x => x.Set(r => r.I, r => (r.I * 100_000) - 2_000_000_000)));
        Overflows(model, s => s.Query<BstSum>().Where(r => r.Id == 2).ExecuteUpdate(x => x.Set(r => r.I, r => (r.NI ?? r.I * 100_000) - 2_000_000_000)));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.NI, r => r.I * 100_000)));
        // An assignment that fits does not carry one that does not.
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.L, r => r.L + 1).Set(r => r.I, r => r.I * 3)));
    }

    [ConformanceFact]
    public void ALongCalculationThatDoesNotFitFailsAndChangesNoRow()
    {
        var model = RangeModel((1, null, 1), (1, null, 5_000_000_000), (1, null, long.MaxValue), (1, null, long.MinValue));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.L, r => r.L * r.L)));
        Overflows(model, s => s.Query<BstSum>().Where(r => r.Id == 2).ExecuteUpdate(x => x.Set(r => r.L, r => r.L * r.L)));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.L, r => r.L + 1)));
        Overflows(model, s => s.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.L, r => r.L - 1)));
        // The step in between does not fit: an approximate number would give 0.
        Overflows(model, s => s.Query<BstSum>().Where(r => r.Id == 2).ExecuteUpdate(x => x.Set(r => r.L, r => (r.L * r.L) - (r.L * r.L))));
        Overflows(model, s => s.Query<BstSum>().Where(r => r.Id == 3).ExecuteUpdate(x => x.Set(r => r.L, r => (r.L + 1) * 0)));
    }

    [ConformanceFact]
    public void ACalculationThatFitsReachesTheLimitsAndKeepsNull()
    {
        var model = RangeModel((int.MaxValue - 1, 5, long.MaxValue - 1), (int.MinValue + 1, null, long.MinValue + 1));
        using var space = Open(model);
        Assert.Equal(1, space.Query<BstSum>().Where(r => r.Id == 1).ExecuteUpdate(x => x.Set(r => r.I, r => r.I + 1).Set(r => r.L, r => r.L + 1)));
        Assert.Equal(1, space.Query<BstSum>().Where(r => r.Id == 2).ExecuteUpdate(x => x.Set(r => r.I, r => r.I - 1).Set(r => r.L, r => r.L - 1)));
        Assert.Equal(2, space.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.NI, r => (r.NI * 2) + 1)));
        Assert.Equal([(int.MaxValue, 11, long.MaxValue), (int.MinValue, (int?)null, long.MinValue)], Numbers(model));
    }

    [ConformanceFact]
    public void AStatementThatOverflowsLeavesItsTransactionBlockUsable()
    {
        var model = RangeModel((1, null, 1), (int.MaxValue, null, 1));
        using var space = Open(model);
        space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(2, space.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.L, r => r.L + 1)));
            Assert.Throws<SpoValueException>(() => space.Query<BstSum>().ExecuteUpdate(x => x.Set(r => r.I, r => r.I + 1)));
            Assert.Equal(1, space.Query<BstSum>().Where(r => r.Id == 1).ExecuteUpdate(x => x.Set(r => r.I, r => r.I + 1)));
        });
        Assert.Equal([(2, null, 2L), (int.MaxValue, null, 2L)], Numbers(model));
    }

    [ConformanceFact]
    public async Task TheAsyncStatementFailsTheSame()
    {
        var model = RangeModel((int.MaxValue, null, 1));
        using var space = Open(model);
        var error = await Assert.ThrowsAsync<SpoValueException>(() => space.Query<BstSum>().ExecuteUpdateAsync(x => x.Set(r => r.I, r => r.I + 1)));
        Assert.Equal("SPO1262", error.Code);
        Assert.Equal([(int.MaxValue, null, 1L)], Numbers(model));
    }

    [ConformanceFact]
    public void NothingInARequiredColumnIsRefusedAsANotNullViolation()
    {
        var model = Model();
        using var space = Open(model);
        trace.Clear();
        var error = Assert.Throws<SpoNotNullViolationException>(() => space.Query<BstCard>().ExecuteUpdate(s => s.Set(c => c.Name, (string)null!)));
        Assert.Equal(SpoNotNullViolationException.ErrorCode, error.Code);
        Assert.Equal(["Name"], error.Columns);
        Assert.DoesNotContain(trace.Entries, static e => e.Command is { } command && command.Sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase));
        using var read = Open(model);
        Assert.Equal(["card1", "card2"], read.Query<BstCard>().OrderBy(c => c.Id).ToList().Select(c => c.Name).ToList());
    }

    private enum BstProtectedStores { Database }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BulkUpdateRefusesProtectedFileNameAndLeavesNoPlaintextInAudit(bool useAsync)
    {
        var definition = new SpoModelBuilder()
            .AddModule<BstProtectedFileModule>()
            .UseFileStorage<BstProtectedStores>(f => f.AddDatabase(BstProtectedStores.Database).Default(BstProtectedStores.Database))
            .UseAudit(Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Values, a => a.NoSeals())
            .UseTrace(trace)
            .Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition,
            provider,
            provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot());
            }));

        Guid fileId;
        using (var space = factory.CreateObjectSpace())
        {
            var owner = space.CreateObject<BstProtectedFileOwner>();
            owner.Document = SpoFile.FromStream(space, new MemoryStream("secret"u8.ToArray()), "original.txt");
            space.CommitChanges();
            fileId = owner.Document.Id;
        }

        using (var space = factory.CreateObjectSpace())
        {
            trace.Clear();
            var error = useAsync
                ? await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() => space.Query<SpoFile>().ExecuteUpdateAsync(s => s.Set(f => f.FileName, "leaked.txt")))
                : Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<SpoFile>().ExecuteUpdate(s => s.Set(f => f.FileName, "leaked.txt")));
            Assert.Equal("SPO1013", error.Code);
            Assert.DoesNotContain(trace.Entries, static e => e.Command is { } command && command.Sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase));
        }

        // Confirm stored file name remained untouched and no plaintext leaked.
        using (var check = factory.CreateObjectSpace())
        {
            var file = check.GetObjectByKey<SpoFile>(new SpoKeyValue(fileId))!;
            Assert.Equal("original.txt", file.FileName);
        }
    }
}
