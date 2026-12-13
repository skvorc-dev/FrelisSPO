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

    // Card P1.CR.21: the content stamp follows what was really assigned, so a repeated attempt is not refused as a changed system field.
    [Fact]
    public void AHandlerThatThrowsForTheDetectedTypeLeavesTheContentStampAsAssigned()
    {
        var file = new SpoFile();
        var handler = new System.ComponentModel.PropertyChangingEventHandler((_, e) =>
        {
            if (e.PropertyName == "DetectedType")
                throw new InvalidOperationException("stop");
        });
        file.PropertyChanging += handler;
        var hash = new byte[32];

        Assert.Throws<InvalidOperationException>(() => file.SpoSetContent(7, hash, "main", "text/plain"));

        var (size, sha256, store, detected) = file.SpoContentStamp!.Value;
        Assert.Equal(file.Size, size);
        Assert.Same(file.Sha256, sha256);
        Assert.Equal(file.Store, store);
        Assert.Null(file.StoredDetectedType);
        Assert.Null(detected); // the stamp does not claim a type the file does not have

        file.PropertyChanging -= handler;
        file.SpoSetContent(7, hash, "main", "text/plain");
        Assert.Equal("text/plain", file.SpoContentStamp!.Value.Detected);
        Assert.Equal("text/plain", file.StoredDetectedType);
    }
}
