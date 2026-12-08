using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("8528b2cc-3d3a-4f3d-bc71-188d9e963bf1")]
public partial class MvOffer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MvLine-Offer")] public partial SpoCollection<MvLine> Lines { get; }
}

[SpoEntity("9c07d439-9aa0-4652-a508-011b0c2decd9")]
public partial class MvLine : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("MvLine-Offer")] public partial MvOffer? Offer { get; set; }

    [SpoAssociation("MvNote-Line")] public partial SpoCollection<MvNote> Notes { get; }
}

[SpoEntity("71154980-58a5-4dfd-b114-65932fa53139")]
public partial class MvNote : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(2), SpoAssociation("MvNote-Line")] public partial MvLine? Line { get; set; }
}

public sealed class MovedReferenceLoadModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MvOffer.SpoMetadata, MvLine.SpoMetadata, MvNote.SpoMetadata];
}

/// <summary>
/// A collection load asks the objects whose reference changed and is not yet saved which owner they belong to. Those objects are of
/// every class of the model: only the ones of the collection's item class are asked; the others are skipped, never cast.
/// </summary>
public abstract class MovedReferenceLoadTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpace Open() => Open(new SpoModelBuilder().AddModule<MovedReferenceLoadModule>().Build(NewProvider()));

    // One offer with line 1, which has one note.
    private Guid Seed()
    {
        using var space = Open();
        var offer = space.CreateObject<MvOffer>();
        offer.Name = "Offer";
        var line = space.CreateObject<MvLine>();
        (line.Number, line.Offer) = (1, offer);
        var note = space.CreateObject<MvNote>();
        (note.Text, note.Line) = ("first", line);
        space.CommitChanges();
        return offer.Id;
    }

    [ConformanceFact]
    public void ACollectionLoadIgnoresAnUnsavedReferenceChangeOfAnotherClass()
    {
        var offerId = Seed();
        using var space = Open();
        var offer = space.GetObjectByKey<MvOffer>(offerId)!;
        var line = Assert.Single(offer.Lines);
        var added = space.CreateObject<MvLine>();
        (added.Number, added.Offer) = (2, offer); // an unsaved reference change of a line

        // The notes' load asks the changed references: the new line is not a note and is skipped, not cast.
        Assert.Equal(["first"], line.Notes.Select(n => n.Text));
        Assert.Equal([1, 2], offer.Lines.Select(l => l.Number).Order());
    }

    [ConformanceFact]
    public void ACollectionLoadIgnoresUnsavedReferenceChangesOfTheItemsChildren()
    {
        var offerId = Seed();
        using var space = Open();
        var offer = space.GetObjectByKey<MvOffer>(offerId)!;
        var other = space.CreateObject<MvNote>();
        (other.Text, other.Line) = ("second", space.Query<MvLine>().Single());

        // The lines' load asks the changed references: the note is skipped, not cast.
        Assert.Equal([1], offer.Lines.Select(l => l.Number));
        Assert.Equal(["first", "second"], offer.Lines[0].Notes.Select(n => n.Text).Order());
    }
}
