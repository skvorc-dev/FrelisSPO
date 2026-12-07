using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Entities;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

/// <summary>The read-only flag in the setter core (card P1.F5.1d, D-118): a read-only object refuses every write before anything happens.</summary>
public sealed class ReadOnlyObjectTests
{
    // As a read-only query makes it: marked, loaded with its row, loading ended.
    private static Watched Loaded(string? title, int count)
    {
        var watched = new Watched();
        watched.SpoMarkReadOnly();
        watched.SpoBeginLoading();
        watched.Title = title;
        watched.Count = count;
        watched.SpoEndLoading();
        return watched;
    }

    [Fact]
    public void LoadingStoresTheRowOfAReadOnlyObjectWithoutAHookOrAChangeBit()
    {
        var watched = Loaded("row", 3);

        Assert.True(watched.SpoIsReadOnly);
        Assert.Equal(("row", 3), (watched.Title, watched.Count));
        Assert.False(watched.SpoHasChanges);
        Assert.Empty(watched.Log);
        Assert.Null(watched.SpoOwner);
    }

    [Fact]
    public void ASetterThrowsBeforeAnythingIsStoredOrNotifiedInBothPropertyStyles()
    {
        var watched = Loaded("row", 3);
        var events = new List<string?>();
        watched.PropertyChanging += (_, e) => events.Add(e.PropertyName);
        watched.PropertyChanged += (_, e) => events.Add(e.PropertyName);

        var field = Assert.Throws<SpoObjectStateException>(() => watched.Title = "other");
        var unbacked = Assert.Throws<SpoObjectStateException>(() => watched.Count = 4);

        Assert.Equal("SPO1089", field.Code);
        Assert.Equal(SpoObjectStateException.ReadOnly, unbacked.Code);
        Assert.Equal(nameof(Watched), field.Entity);
        Assert.Equal(("row", 3), (watched.Title, watched.Count));
        Assert.False(watched.SpoHasChanges);
        Assert.Empty(watched.Log); // no OnChanging, no OnChanged
        Assert.Empty(events);
    }

    [Fact]
    public void AnEqualValueAndTheIdAreRefusedToo()
    {
        var watched = Loaded("row", 3);

        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => watched.Title = "row").Code);
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => watched.Count = 3).Code);
        // The read-only rule comes before the rule for the Id of a loaded object (SPO1072).
        Assert.Equal("SPO1089", Assert.Throws<SpoObjectStateException>(() => watched.Id = Guid.NewGuid()).Code);
    }

    [Theory]
    [InlineData("en", "was read by a read-only query and cannot be changed")]
    [InlineData("de", "wurde von einer schreibgeschützten Abfrage gelesen")]
    [InlineData("es", "fue leído por una consulta de solo lectura")]
    [InlineData("hr", "pročitan je upitom samo za čitanje")]
    public void TheMessageIsLocalizedAndNamesTheClassOnly(string culture, string expected)
    {
        var watched = Loaded("secret-value", 3);
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            var message = Assert.Throws<SpoObjectStateException>(() => watched.Title = "other-secret").Message;

            Assert.Contains(expected, message, StringComparison.Ordinal);
            Assert.Contains("'Watched'", message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void LinkingAReadOnlyObjectAsATargetDoesNotChangeIt()
    {
        var target = Loaded("row", 3);
        target.SpoBeginLoading();
        target.Id = Guid.NewGuid();
        target.SpoEndLoading();

        target.SpoMarkLinkedCore(null);

        Assert.False(target.SpoIsLinked);
        Assert.Null(target.SpoOwner);
    }

    [Fact]
    public void ASetterOnAnObjectThatIsNotReadOnlyStillAllocatesNothing()
    {
        var thing = new NoSetterHooks();
        thing.Low = 1;
        thing.Low = 2; // the old-value store exists from here on

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            thing.Low = 1000 + i;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.False(thing.SpoIsReadOnly);
    }
}
