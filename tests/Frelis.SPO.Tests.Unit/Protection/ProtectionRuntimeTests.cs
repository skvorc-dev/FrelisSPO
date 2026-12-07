using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>The runtime that encrypts and decrypts protected values and counts what it does (card P1.F16.4, D-93).</summary>
public sealed class ProtectionRuntimeTests
{
    private static readonly byte[] Key = [.. Enumerable.Range(3, 32).Select(i => (byte)i)];
    private static readonly Guid KeyId = Guid.CreateVersion7();
    private static readonly EntityId Entity = new(new Guid("7a1c5e10-0000-4000-8000-000000000001"));

    private static ProtectedColumn Column(Type type, bool nullable = false, string name = "Secret") =>
        new(0, new PropertyMetadata(5, name, type, nullable, type.IsEnum ? Enum.GetUnderlyingType(type) : null) { Protection = new ProtectionMetadata(isPersonalData: false) },
            "App.Customer", "Customer", name);

    private static byte[] Bound(int row) => BoundData.Create(Guid.Empty, Guid.Empty, Entity, 5, row);

    private enum Level
    {
        Low = 1,
        High = 9,
    }

    [Fact]
    public void AValueSealedForARowOpensForThatRowAndTheCountersFollow()
    {
        var runtime = new ProtectionRuntime();
        var column = Column(typeof(string));
        using var key = UnwrappedKey.Live(KeyId, KeyKind.Privacy, (byte[])Key.Clone());

        var stored = runtime.Seal(column, "plain", key, Bound(1));

        Assert.Equal(KeyId, ProtectionRuntime.KeyIdOf(column, stored));
        Assert.Equal("plain", runtime.Open(column, stored, key, Bound(1)));
        Assert.Equal((1, 1, 1), (runtime.Sealed, runtime.Opened, runtime.OpenedOf("App.Customer", "Secret")));
        Assert.Equal(0, runtime.OpenedOf("App.Customer", "Other"));
    }

    [Fact]
    public void AValueOpenedForAnotherRowIsTheTypedErrorAndIsNotCounted()
    {
        var runtime = new ProtectionRuntime();
        var column = Column(typeof(string));
        using var key = UnwrappedKey.Live(KeyId, KeyKind.Privacy, (byte[])Key.Clone());
        var stored = runtime.Seal(column, "plain", key, Bound(1));

        var failure = Assert.Throws<SpoCiphertextInvalidException>(() => runtime.Open(column, stored, key, Bound(2)));

        Assert.Equal(("App.Customer", "Secret"), (failure.Entity, failure.Property));
        Assert.Equal(0, runtime.Opened);
    }

    [Theory]
    [InlineData(typeof(string), false, null)]
    [InlineData(typeof(string), true, null)]
    [InlineData(typeof(int), true, null)]
    [InlineData(typeof(byte[]), false, null)]
    [InlineData(typeof(int), false, 0)]
    [InlineData(typeof(long), false, 0L)]
    [InlineData(typeof(bool), false, false)]
    [InlineData(typeof(double), false, 0d)]
    public void AnErasedValueIsNullForAReferenceOrNullableTypeAndTheDefaultOtherwise(Type type, bool nullable, object? expected) =>
        Assert.Equal(expected, Column(type, nullable).ErasedValue);

    [Fact]
    public void TheErasedValueOfTheOtherSupportedValueTypesIsTheirDefault()
    {
        Assert.Equal(0m, Column(typeof(decimal)).ErasedValue);
        Assert.Equal(Guid.Empty, Column(typeof(Guid)).ErasedValue);
        Assert.Equal(default(DateOnly), Column(typeof(DateOnly)).ErasedValue);
        Assert.Equal(default(DateTime), Column(typeof(DateTime)).ErasedValue);
        Assert.Equal(default(DateTimeOffset), Column(typeof(DateTimeOffset)).ErasedValue);
        Assert.Equal((Level)0, Column(typeof(Level)).ErasedValue);
        Assert.IsType<Level>(Column(typeof(Level)).ErasedValue);
    }
}
