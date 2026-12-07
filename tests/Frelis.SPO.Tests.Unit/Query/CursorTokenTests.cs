using System.Buffers.Text;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public sealed class CursorTokenTests
{
    private static byte[] Secret(int start, int length = 32) => [.. Enumerable.Range(start, length).Select(i => (byte)i)];

    private static CursorKeyRing Ring(params byte[][] secrets) => CursorKeyRing.TryCreate(secrets.Select(s => (ReadOnlyMemory<byte>)s)) ?? throw new InvalidOperationException();

    private static readonly IReadOnlyList<KeysetKey> Keys =
    [
        new("Score", new SchemaColumn("Score", SpoStorageType.Int32, true), false, null, true, true),
        new("Id", new SchemaColumn("Id", SpoStorageType.Guid, false), false, null, false, true),
    ];

    private static readonly Guid Id = Guid.Parse("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d01");
    private static readonly byte[] Query = [1, 2, 3, 4];

    private static string Issue(CursorKeyRing ring, int? score = 5, byte[]? query = null) => CursorToken.Create(ring, query ?? Query, [score, Id])!;

    private static SpoCursorException Refused(CursorKeyRing ring, string token, byte[]? query = null) =>
        Assert.Throws<SpoCursorException>(() => CursorToken.Read(ring, token, query ?? Query, Keys));

    private static bool Decodes(string text, out byte[] bytes)
    {
        try
        {
            bytes = Base64Url.DecodeFromChars(text);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    private static string Flip(string token, int index, byte mask = 1)
    {
        var bytes = Base64Url.DecodeFromChars(token);
        bytes[index] ^= mask;
        return Base64Url.EncodeToString(bytes);
    }

    [Fact]
    public void ATokenRoundTripsItsValuesAndANullKey()
    {
        var ring = Ring(Secret(1));
        Assert.Equal([5, Id], CursorToken.Read(ring, Issue(ring), Query, Keys));
        Assert.Equal([null, Id], CursorToken.Read(ring, Issue(ring, score: null), Query, Keys));
    }

    [Fact]
    public void ATokenIsUrlSafeUnpaddedAndStableForTheSameKeysAndQuery()
    {
        var token = Issue(Ring(Secret(1)));
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
        Assert.Equal(token, Issue(Ring(Secret(1))));
        Assert.NotEqual(token, Issue(Ring(Secret(2))));
        Assert.True(token.Length <= CursorToken.MaxChars);
    }

    [Fact]
    public void ABitFlippedInEachRegionGivesTheRightFailure()
    {
        var ring = Ring(Secret(1));
        var token = Issue(ring);
        var length = Base64Url.DecodeFromChars(token).Length;
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, 0)).Failure); // version
        Assert.Equal(SpoCursorFailure.Expired, Refused(ring, Flip(token, 1)).Failure); // key id
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, 9)).Failure); // fingerprint
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, 25)).Failure); // key count
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, 27)).Failure); // payload
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, length - 33)).Failure); // last payload byte
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, length - 1)).Failure); // signature
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, length - 1, 0x80)).Failure);
    }

    [Fact]
    public void AnotherVersionIsInvalidEvenWhenSignedByTheSameKey()
    {
        var ring = Ring(Secret(1));
        var bytes = Base64Url.DecodeFromChars(Issue(ring));
        bytes[0] = 2; // a later version we do not know
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Base64Url.EncodeToString(bytes)).Failure);
        bytes[0] = 0;
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Base64Url.EncodeToString(bytes)).Failure);
    }

    [Fact]
    public void TruncatedAndExtendedAndMalformedTextIsInvalid()
    {
        var ring = Ring(Secret(1));
        var token = Issue(ring);
        foreach (var bad in new[] { string.Empty, "A", new string('A', 77), token[..^1], token[..^4], token[..50], token + "AAAA", token + "=", token + "==", " " + token, token + " ", token.Insert(8, "\n"),
            token.Replace('_', '/').Replace('-', '+') + "!", new string('A', 1025), new string('A', 4096), "😀" + token[1..] })
            Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, bad).Failure);
    }

    [Fact]
    public void ALengthOfOneModuloFourAndANonCanonicalLastCharacterAreInvalid()
    {
        var ring = Ring(Secret(1));
        var token = Issue(ring);
        var oneMore = token.Length % 4 == 0 ? token + "A" : token[..(token.Length - token.Length % 4 + 1)];
        Assert.Equal(1, oneMore.Length % 4);
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, oneMore).Failure);
        var canonical = Base64Url.DecodeFromChars(token);
        var alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var spare = alphabet.Select(c => token[..^1] + c).Where(v => v != token && Decodes(v, out var bytes) && bytes.AsSpan().SequenceEqual(canonical)).ToList();
        foreach (var variant in spare)
            Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, variant).Failure);
    }

    [Fact]
    public void AnOversizedTokenIsRefusedBeforeAnySignatureIsComputed()
    {
        var ring = Ring(Secret(1));
        var token = Issue(ring);
        var before = ring.MacComputations;
        Refused(ring, new string('A', 1025));
        Refused(ring, new string('A', 2048));
        Refused(ring, new string('A', 77));
        Refused(ring, "!!!!" + token[4..]);
        Assert.Equal(before, ring.MacComputations);
        Refused(ring, Flip(token, 27));
        Assert.Equal(before + 1, ring.MacComputations); // the right size is checked, once
    }

    [Fact]
    public void AnUnknownKeyIdStillCostsOneSignatureAndIsExpired()
    {
        var mine = Ring(Secret(1));
        var foreign = Issue(Ring(Secret(50)));
        var before = mine.MacComputations;
        Assert.Equal(SpoCursorFailure.Expired, Refused(mine, foreign).Failure);
        Assert.Equal(before + 1, mine.MacComputations);
    }

    [Fact]
    public void AKeyThatWasRemovedExpiresItsCursorsAndAnOldKeyStillVerifies()
    {
        var oldRing = Ring(Secret(1));
        var oldToken = Issue(oldRing);
        var rotated = Ring(Secret(70), Secret(1)); // new first, old kept
        Assert.Equal([5, Id], CursorToken.Read(rotated, oldToken, Query, Keys));
        Assert.NotEqual(oldToken, Issue(rotated)); // new tokens use the first key
        Assert.Equal([5, Id], CursorToken.Read(Ring(Secret(70)), Issue(rotated), Query, Keys));
        Assert.Equal(SpoCursorFailure.Expired, Refused(Ring(Secret(70)), oldToken).Failure);
    }

    [Fact]
    public void AnotherQueryIsNotThisQueryAndIsCheckedAfterTheSignature()
    {
        var ring = Ring(Secret(1));
        var token = Issue(ring);
        Assert.Equal(SpoCursorFailure.NotThisQuery, Refused(ring, token, [1, 2, 3, 5]).Failure);
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, Flip(token, 9), [1, 2, 3, 5]).Failure); // a changed token is Invalid first
    }

    [Fact]
    public void AKeyCountThatIsNotTheQueriesIsInvalidAndANullInANonNullableKeyToo()
    {
        var ring = Ring(Secret(1));
        var token = CursorToken.Create(ring, Query, [5, Id, 7])!;
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, token).Failure);
        var nullId = CursorToken.Create(ring, Query, [5, null])!;
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, nullId).Failure);
        var wrongType = CursorToken.Create(ring, Query, [5L, Id])!;
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, wrongType).Failure);
    }

    [Fact]
    public void ATokenOverTheCapIsNotIssuedAndNotSigned()
    {
        var ring = Ring(Secret(1));
        var before = ring.MacComputations;
        Assert.Null(CursorToken.Create(ring, Query, [new string('x', 900), Id]));
        Assert.Equal(before, ring.MacComputations);
        Assert.NotNull(CursorToken.Create(ring, Query, [new string('x', 500), Id]));
    }

    [Fact]
    public void NeitherMessageNorToStringEchoesTheTokenOrAKey()
    {
        var ring = Ring(Secret(1));
        var token = Issue(ring);
        var error = Refused(ring, Flip(token, 27));
        Assert.DoesNotContain(token, error.Message + error, StringComparison.Ordinal);
        Assert.DoesNotContain(token[..20], error.Message + error, StringComparison.Ordinal);
        Assert.Null(error.InnerException);
        Assert.Empty(error.Data);
        Assert.Equal("CursorKeyRing", ring.ToString());
    }

    [Fact]
    public void KeysAreCheckedAndCopied()
    {
        Assert.Null(CursorKeyRing.TryCreate([]));
        Assert.Null(CursorKeyRing.TryCreate([Secret(1, 31)]));
        Assert.Null(CursorKeyRing.TryCreate([Secret(1, 1025)]));
        Assert.Null(CursorKeyRing.TryCreate([Secret(1), Secret(1)]));
        Assert.Null(CursorKeyRing.TryCreate(Enumerable.Range(0, 9).Select(i => (ReadOnlyMemory<byte>)Secret(i * 40))));
        Assert.NotNull(CursorKeyRing.TryCreate(Enumerable.Range(0, 8).Select(i => (ReadOnlyMemory<byte>)Secret(i * 40))));
        Assert.NotNull(CursorKeyRing.TryCreate([Secret(1, 32), Secret(1, 1024)]));

        var secret = Secret(1);
        var ring = CursorKeyRing.TryCreate([secret])!;
        var token = Issue(ring);
        Array.Clear(secret); // the caller's array is not the ring's
        Assert.Equal([5, Id], CursorToken.Read(ring, token, Query, Keys));
    }

    [Fact]
    public void TheProcessRingIsOneRandomKeyAndNoOtherRingVerifiesItsTokens()
    {
        var token = Issue(CursorKeyRing.Process);
        Assert.Equal([5, Id], CursorToken.Read(CursorKeyRing.Process, token, Query, Keys));
        Assert.Equal(SpoCursorFailure.Expired, Refused(Ring(Secret(1)), token).Failure); // another process has another key
        Assert.Same(CursorKeyRing.Process, CursorKeyRing.Process);
    }

    [Fact]
    public void RingsOfTheSameKeysAreEqual()
    {
        Assert.Equal(Ring(Secret(1), Secret(9)), Ring(Secret(1), Secret(9)));
        Assert.NotEqual(Ring(Secret(1), Secret(9)), Ring(Secret(9), Secret(1)));
    }

    private static readonly DateTimeOffset IssuedAt = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private static string IssueTimed(CursorKeyRing ring, int? score = 5, DateTimeOffset? issuedAt = null) =>
        CursorToken.Create(ring, Query, [score, Id], issuedAt ?? IssuedAt)!;

    private static IReadOnlyList<object?> ReadTimed(CursorKeyRing ring, string token, DateTimeOffset? now = null, byte[]? query = null) =>
        CursorToken.Read(ring, token, query ?? Query, Keys, now ?? IssuedAt, Lifetime);

    private static SpoCursorException RefusedTimed(CursorKeyRing ring, string token, DateTimeOffset? now = null, byte[]? query = null) =>
        Assert.Throws<SpoCursorException>(() => ReadTimed(ring, token, now, query));

    [Fact]
    public void ATimedTokenRoundTripsItsValuesAndCarriesItsIssueTime()
    {
        var ring = Ring(Secret(1));
        var token = IssueTimed(ring);
        Assert.Equal([5, Id], ReadTimed(ring, token));
        Assert.Equal([null, Id], ReadTimed(ring, IssueTimed(ring, score: null)));
        var bytes = Base64Url.DecodeFromChars(token);
        Assert.Equal(CursorToken.TimedVersion, bytes[0]);
        Assert.Equal(IssuedAt.ToUnixTimeSeconds(), System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(25, 8)));
        Assert.Equal(2, bytes[33]);
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
    }

    [Fact]
    public void ALocalTokenIsUnchangedByTheTimedVersion()
    {
        var ring = Ring(Secret(1));
        var local = Base64Url.DecodeFromChars(Issue(ring));
        var timed = Base64Url.DecodeFromChars(IssueTimed(ring));
        Assert.Equal(CursorToken.Version, local[0]);
        Assert.Equal(timed.Length - 8, local.Length);
        Assert.Equal(timed.AsSpan(0, 25).ToArray()[1..], local.AsSpan(0, 25).ToArray()[1..]); // same key id and fingerprint
        Assert.Equal(timed.AsSpan(33, timed.Length - 33 - 32).ToArray(), local.AsSpan(25, local.Length - 25 - 32).ToArray()); // same count and values
    }

    [Fact]
    public void ATimedTokenIsValidAtExactlyItsLifetimeAndExpiredOneSecondLater()
    {
        var ring = Ring(Secret(1));
        var token = IssueTimed(ring);
        Assert.Equal([5, Id], ReadTimed(ring, token, IssuedAt + Lifetime));
        Assert.Equal(SpoCursorFailure.Expired, RefusedTimed(ring, token, IssuedAt + Lifetime + TimeSpan.FromSeconds(1)).Failure);
        Assert.Equal(SpoCursorFailure.Expired, RefusedTimed(ring, token, IssuedAt.AddYears(10)).Failure);
    }

    [Fact]
    public void ATimedTokenFromTheFutureIsInvalidBeyondSixtySecondsOfSkew()
    {
        var ring = Ring(Secret(1));
        var token = IssueTimed(ring);
        Assert.Equal([5, Id], ReadTimed(ring, token, IssuedAt - TimeSpan.FromSeconds(60)));
        Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, token, IssuedAt - TimeSpan.FromSeconds(61)).Failure);
        Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, IssueTimed(ring, issuedAt: DateTimeOffset.MaxValue), IssuedAt).Failure);
    }

    [Fact]
    public void ANonPositiveLifetimeIsAnArgumentError()
    {
        var ring = Ring(Secret(1));
        var token = IssueTimed(ring);
        Assert.Throws<ArgumentOutOfRangeException>(() => CursorToken.Read(ring, token, Query, Keys, IssuedAt, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => CursorToken.Read(ring, token, Query, Keys, IssuedAt, TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public void ABitFlippedInEachRegionOfATimedTokenGivesTheRightFailureAndABadSignatureIsNeverExpired()
    {
        var ring = Ring(Secret(1));
        var token = IssueTimed(ring);
        var length = Base64Url.DecodeFromChars(token).Length;
        // Read long after the lifetime: a changed token must still be Invalid, never Expired, since the time is under the MAC.
        var late = IssuedAt.AddYears(1);
        foreach (var now in new[] { IssuedAt, late })
        {
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, 0), now).Failure); // version
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, 9), now).Failure); // fingerprint
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, 24), now).Failure); // last fingerprint byte
            for (var i = 25; i < 33; i++)
            {
                Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, i), now).Failure); // issue time, each byte
                Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, i, 0x80), now).Failure);
            }
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, 33), now).Failure); // key count
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, 35), now).Failure); // value
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, length - 33), now).Failure); // last value byte
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, length - 32), now).Failure); // first MAC byte
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, length - 1), now).Failure); // last MAC byte
            Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, length - 1, 0x80), now).Failure);
            // An unknown key id is Expired, as for a local cursor: it reads as a key that was rotated out, after the same dummy MAC.
            Assert.Equal(SpoCursorFailure.Expired, RefusedTimed(ring, Flip(token, 1), now).Failure);
        }
    }

    [Fact]
    public void AnUnknownKeyIdInATimedTokenStillCostsOneSignature()
    {
        var mine = Ring(Secret(1));
        var foreign = IssueTimed(Ring(Secret(50)));
        var before = mine.MacComputations;
        Assert.Equal(SpoCursorFailure.Expired, RefusedTimed(mine, foreign).Failure);
        Assert.Equal(before + 1, mine.MacComputations);
    }

    [Fact]
    public void EachVersionIsReadOnlyByItsOwnReader()
    {
        var ring = Ring(Secret(1));
        var local = Issue(ring);
        var timed = IssueTimed(ring);
        var before = ring.MacComputations;
        Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, local).Failure);
        Assert.Equal(SpoCursorFailure.Invalid, Refused(ring, timed).Failure);
        Assert.Equal(before, ring.MacComputations); // refused at the version byte, before any signature
    }

    [Fact]
    public void AnotherQueryIsNotThisQueryForATimedTokenAndIsCheckedBeforeTheTime()
    {
        var ring = Ring(Secret(1));
        var token = IssueTimed(ring);
        Assert.Equal(SpoCursorFailure.NotThisQuery, RefusedTimed(ring, token, query: [1, 2, 3, 5]).Failure);
        Assert.Equal(SpoCursorFailure.NotThisQuery, RefusedTimed(ring, token, IssuedAt.AddYears(1), [1, 2, 3, 5]).Failure);
        Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, Flip(token, 9), query: [1, 2, 3, 5]).Failure);
    }

    [Fact]
    public void ARotatedKeyRingSignsTimedTokensWithTheNewKeyAndStillVerifiesTheOld()
    {
        var oldRing = Ring(Secret(1));
        var oldToken = IssueTimed(oldRing);
        var rotated = Ring(Secret(70), Secret(1));
        Assert.Equal([5, Id], ReadTimed(rotated, oldToken));
        var newToken = IssueTimed(rotated);
        Assert.NotEqual(oldToken, newToken);
        Assert.Equal([5, Id], ReadTimed(Ring(Secret(70)), newToken));
        Assert.Equal(SpoCursorFailure.Expired, RefusedTimed(Ring(Secret(70)), oldToken).Failure);
    }

    [Fact]
    public void ATimedTokenOverTheCapIsNotIssuedAndNotSigned()
    {
        var ring = Ring(Secret(1));
        var before = ring.MacComputations;
        Assert.Null(CursorToken.Create(ring, Query, [new string('x', 900), Id], IssuedAt));
        Assert.Equal(before, ring.MacComputations);
        var fits = CursorToken.Create(ring, Query, [new string('x', 500), Id], IssuedAt);
        Assert.NotNull(fits);
        Assert.True(fits.Length <= CursorToken.MaxChars);
        Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, new string('A', 1025)).Failure);
        Assert.Equal(SpoCursorFailure.Invalid, RefusedTimed(ring, new string('A', 87)).Failure);
    }

    [Fact]
    public void NoTimedRefusalMessageEchoesTheToken()
    {
        var ring = Ring(Secret(1));
        var token = IssueTimed(ring);
        var errors = new[]
        {
            RefusedTimed(ring, Flip(token, 35)),
            RefusedTimed(ring, token, IssuedAt.AddYears(1)),
            RefusedTimed(ring, token, IssuedAt.AddMinutes(-5)),
            RefusedTimed(ring, token, query: [9]),
            RefusedTimed(ring, Flip(token, 1)),
            RefusedTimed(ring, Issue(ring)),
        };
        foreach (var error in errors)
        {
            Assert.DoesNotContain(token[..20], error.Message + error, StringComparison.Ordinal);
            Assert.DoesNotContain(IssuedAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
            Assert.Null(error.InnerException);
            Assert.Empty(error.Data);
        }
    }
}
