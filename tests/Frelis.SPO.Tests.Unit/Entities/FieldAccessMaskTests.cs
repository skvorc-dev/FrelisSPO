using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Xunit;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

namespace Frelis.SPO.Tests.Unit.Entities;

/// <summary>
/// The not-granted state of field access (card P1.F10.9): kept beside the object, so an object of a model without field access is as
/// big as before (see also <see cref="LoadGroupAllocationTests"/>, which holds the bytes per loaded object); a set slot reads the code's
/// own value, and a slot back at its loaded state is not granted again.
/// </summary>
public sealed class FieldAccessMaskTests
{
    [Fact]
    public void TheMaskAddsNoFieldToAnObject()
    {
        var fields = typeof(SPOLiteObject).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["PropertyChanged", "PropertyChanging", "changed", "changedAbove", "oldBase", "oldValues", "owner", "slotCount", "state", "values"], fields);
    }

    [Fact]
    public void ANotGrantedSlotThrowsUntilTheCodeSetsIt()
    {
        var item = new LiteLabel();
        var slot = item.SpoSlotOf(nameof(LiteLabel.Text));
        item.SpoSetNotGranted([1UL << slot]);

        var error = Assert.Throws<SpoFieldNotGrantedException>(() => item.Text);
        Assert.Equal(nameof(LiteLabel.Text), error.Property);

        item.Text = "own";
        Assert.Equal("own", item.Text);
        Assert.False(item.SpoIsNotGranted(slot));
        Assert.True(item.SpoIsNotGranted(slot, original: true));

        item.SpoSetNotGranted(null);
        Assert.False(item.SpoIsNotGranted(slot, original: true));
    }
    [Fact]
    public void ExplicitDefaultAssignmentsToWithheldFieldsAreTracked()
    {
        var item = new LiteLabel();
        var slot = item.SpoSlotOf(nameof(LiteLabel.Text));
        item.SpoSetNotGranted([1UL << slot]);
        Assert.Throws<SpoFieldNotGrantedException>(() => _ = item.Text);

        item.Text = null;
        Assert.Null(item.Text);
        Assert.True(item.SpoIsChanged(slot));
        Assert.False(item.SpoIsNotGranted(slot));
        Assert.True(item.SpoIsNotGranted(slot, original: true));
    }

}
