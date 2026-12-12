using Frelis.SPO.Abstractions.Files;
using Xunit;
#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

namespace Frelis.SPO.Tests.Unit.Files;

/// <summary>Card P1.CR.19: the locator a commit stamps on a file stays consistent with the stored value when a handler throws.</summary>
public sealed class SpoFileLocatorTests
{
    [Fact]
    public void AHandlerThatThrowsBeforeTheLocatorIsStoredLeavesTheStampAsItWas()
    {
        var file = new SpoFile();
        var handler = new System.ComponentModel.PropertyChangingEventHandler((_, e) =>
        {
            if (e.PropertyName == "ContentId")
                throw new InvalidOperationException("stop");
        });
        file.PropertyChanging += handler;

        Assert.Throws<InvalidOperationException>(() => file.SpoSetLocator(Guid.NewGuid()));

        Assert.Null(file.SpoLocatorStamp);
        Assert.Null(file.SuppliedFileProtectionField);
        file.PropertyChanging -= handler;
        var locator = Guid.NewGuid();
        file.SpoSetLocator(locator);
        Assert.Equal(locator, file.SpoLocatorStamp);
        Assert.Equal(locator, file.StoredContentId);
        Assert.Null(file.SuppliedFileProtectionField);
    }

    [Fact]
    public void AHandlerThatThrowsAfterTheLocatorIsStoredKeepsTheNewStamp()
    {
        var file = new SpoFile();
        file.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "ContentId")
                throw new InvalidOperationException("stop");
        };
        var locator = Guid.NewGuid();

        Assert.Throws<InvalidOperationException>(() => file.SpoSetLocator(locator));

        Assert.Equal(locator, file.SpoLocatorStamp);
        Assert.Equal(locator, file.StoredContentId);
        Assert.Null(file.SuppliedFileProtectionField);
    }

    [Fact]
    public void ClearingTheLocatorOfAnAttemptLeavesNoContentIdAndNoStamp()
    {
        var file = new SpoFile();
        file.SpoSetLocator(Guid.NewGuid());

        file.SpoClearLocator();

        Assert.Null(file.SpoLocatorStamp);
        Assert.Equal(file.Id, file.StoredContentId);
        Assert.Null(file.SuppliedFileProtectionField);
    }
}
