using System.Text;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>
/// Wrapping a key under its parent (card P1.F16.3a, D-93). The golden vectors were computed outside this code base; a change to one
/// of them is a change of the stored format and needs a new version.
/// </summary>
public sealed class KeyWrapTests
{
    private static readonly byte[] Parent = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    private static readonly byte[] Key = [.. Enumerable.Range(0x40, 32).Select(i => (byte)i)];
    private static readonly Guid Tenant = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid KeyId = new("0190f7c2-1111-7abc-8def-0123456789ab");
    private static readonly Guid ParentId = new("0190f7c2-3333-7abc-8def-0123456789ab");
    private const string Owner = "7a1c5e10-0000-4000-8000-000000000001:Šifra-€";

    private static byte[] Bound() => KeyWrap.BoundData(Tenant, KeyId, ParentId, KeyKind.Person, Owner);

    // The nonce of the vectors is a0..ab.
    private static readonly ValueCodec.RandomFill Fixed = destination =>
    {
        for (var i = 0; i < destination.Length; i++)
            destination[i] = (byte)(0xa0 + i);
    };

    [Theory]
    [InlineData(true,
        "01111111112222333344445555555555550190f7c211117abc8def0123456789ab0190f7c233337abc8def0123456789ab0637613163356531302d303030302d343030302d383030302d3030303030303030303030313ac5a0696672612de282ac",
        "01a0a1a2a3a4a5a6a7a8a9aaaba6593e6e018e44f82a2ccd984b378e9120fd0b43c6e2143bc4577cdd23f62b5e164602fb89117f7834c6f90b25a99f47")]
    [InlineData(false,
        "01000000000000000000000000000000000190f7c211117abc8def0123456789ab0000000000000000000000000000000002",
        "01a0a1a2a3a4a5a6a7a8a9aaaba6593e6e018e44f82a2ccd984b378e9120fd0b43c6e2143bc4577cdd23f62b5e03370e5780e40fe6b5d0b8e591ce0a73")]
    public void AWrapHasExactlyTheCommittedBytesAndUnwraps(bool person, string boundData, string wrapped)
    {
        var bound = person ? Bound() : KeyWrap.BoundData(Guid.Empty, KeyId, Guid.Empty, KeyKind.Privacy, string.Empty);
        Assert.Equal(boundData, Convert.ToHexStringLower(bound));

        Assert.Equal(wrapped, Convert.ToHexStringLower(KeyWrap.Wrap(Parent, Key, bound, Fixed)));

        var key = new byte[32];
        Assert.True(KeyWrap.TryUnwrap(Parent, Convert.FromHexString(wrapped), bound, key));
        Assert.Equal(Key, key);
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("key")]
    [InlineData("parent")]
    [InlineData("kind")]
    [InlineData("owner")]
    public void AKeyRowMovedOrChangedDoesNotUnwrap(string changed)
    {
        var wrapped = KeyWrap.Wrap(Parent, Key, Bound(), Fixed);
        var other = new Guid("22222222-2222-2222-2222-222222222222");

        var moved = KeyWrap.BoundData(
            changed == "tenant" ? other : Tenant,
            changed == "key" ? other : KeyId,
            changed == "parent" ? other : ParentId,
            changed == "kind" ? KeyKind.Retention : KeyKind.Person,
            changed == "owner" ? Owner + "x" : Owner);

        var key = Enumerable.Repeat((byte)7, 32).ToArray();
        Assert.False(KeyWrap.TryUnwrap(Parent, wrapped, moved, key));
        Assert.Equal(new byte[32], key);
    }

    [Fact]
    public void AnotherParentADamagedByteOrAnotherLengthDoesNotUnwrap()
    {
        var wrapped = KeyWrap.Wrap(Parent, Key, Bound(), Fixed);
        var key = new byte[32];

        Assert.False(KeyWrap.TryUnwrap(Key, wrapped, Bound(), key));
        Assert.False(KeyWrap.TryUnwrap(Parent, wrapped[..^1], Bound(), key));
        Assert.False(KeyWrap.TryUnwrap(Parent, [.. wrapped, 0], Bound(), key));
        Assert.False(KeyWrap.TryUnwrap(Parent, [], Bound(), key));
        for (var i = 0; i < wrapped.Length; i++)
        {
            var damaged = (byte[])wrapped.Clone();
            damaged[i] ^= 1;
            Assert.False(KeyWrap.TryUnwrap(Parent, damaged, Bound(), key), "byte " + i);
            Assert.Equal(new byte[32], key);
        }
    }

    [Fact]
    public void TwoWrapsOfOneKeyDiffer()
    {
        var one = KeyWrap.Wrap(Parent, Key, Bound(), System.Security.Cryptography.RandomNumberGenerator.Fill);
        var two = KeyWrap.Wrap(Parent, Key, Bound(), System.Security.Cryptography.RandomNumberGenerator.Fill);

        Assert.NotEqual(one, two);
        Assert.Equal(61, one.Length);
        Assert.DoesNotContain(Convert.ToHexString(Key), Convert.ToHexString(one), StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorsShowNoKeyAndNoOwner()
    {
        var secret = Encoding.ASCII.GetBytes("KEY-MARKER-0123456789-ABCDEFGHIJ");

        var errors = new[]
        {
            Assert.Throws<ArgumentException>(() => KeyWrap.Wrap(secret.AsSpan(0, 31), secret, Bound(), Fixed)),
            Assert.Throws<ArgumentException>(() => KeyWrap.Wrap(secret, secret.AsSpan(0, 31), Bound(), Fixed)),
            Assert.Throws<ArgumentException>(() => KeyWrap.TryUnwrap(secret.AsSpan(0, 31), new byte[61], Bound(), new byte[32])),
            Assert.Throws<ArgumentException>(() => KeyWrap.TryUnwrap(secret, new byte[61], Bound(), new byte[31])),
            Assert.Throws<ArgumentException>(() => KeyWrap.BoundData(Tenant, KeyId, ParentId, KeyKind.Person, "KEY-MARKER\uD800")),
        };

        foreach (var error in errors)
        {
            Assert.DoesNotContain("KEY-MARKER", error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexString(secret), error.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
