using Frelis.SPO.Security;
using Frelis.SPO.Security.Passwords;
using Frelis.SPO.Security.Passwords.Argon2Port;
using Frelis.SPO.Tests.Unit.Availability;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Passwords;

public sealed class PasswordHasherTests
{
    [Fact]
    public void DigestCleanupClearsBufferedStateAfterFinalizationFails()
    {
        var digest = new Blake2bDigest(256);
        digest.BlockUpdate(Repeated(9, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => digest.DoFinal(new byte[1], 0));
        Assert.IsAssignableFrom<IDisposable>(digest).Dispose();

        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var buffer = Assert.IsType<byte[]>(typeof(Blake2bDigest).GetField("buffer", flags)!.GetValue(digest));
        var chaining = Assert.IsType<ulong[]>(typeof(Blake2bDigest).GetField("chainValue", flags)!.GetValue(digest));
        Assert.All(buffer, value => Assert.Equal(0, value));
        Assert.All(chaining, value => Assert.Equal(0UL, value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ThePortablePortRejectsInvalidMemorySize(int memory)
    {
        var generator = new Argon2BytesGenerator();
        Assert.Throws<ArgumentOutOfRangeException>(() => generator.Init(new Argon2Parameters(memory, 1, 1, new byte[16])));
    }

    [Fact]
    public void ThePortablePortMatchesTheRfc9106Argon2idVector()
    {
        var hash = new byte[32];
        var generator = new Argon2BytesGenerator();
        generator.Init(new Argon2Parameters(32, 3, 4, Repeated(2, 16), Repeated(3, 8), Repeated(4, 12)));

        generator.GenerateBytes(Repeated(1, 32), hash);

        Assert.Equal("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659", Convert.ToHexStringLower(hash));
    }

    [Fact]
    public void TheProductionCostsMatchTheIndependentOneLaneVector()
    {
        var hash = new byte[32];
        var generator = new Argon2BytesGenerator();
        generator.Init(new Argon2Parameters(65_536, 3, 1, Repeated(2, 16)));

        generator.GenerateBytes(Repeated(1, 32), hash);

        Assert.Equal("577a81cb3dc2546446cda5871efa74c3393a40b1708589be07bd4c95afd1223e", Convert.ToHexStringLower(hash));
    }

    [Fact]
    public async Task RandomSaltsDifferAndOnlyTheCorrectPasswordVerifies()
    {
        using var hasher = new PasswordHasher(PasswordHashSettings.Default);
        var password = SpoPasswordPolicy.Default.GeneratePassword();

        var first = await hasher.HashAsync(password);
        var second = await hasher.HashAsync(password);

        Assert.Equal(PasswordHashStatus.Succeeded, first.Status);
        Assert.Equal(PasswordHashStatus.Succeeded, second.Status);
        Assert.NotEqual(first.Phc, second.Phc);
        Assert.Equal(new PasswordVerification(PasswordHashStatus.Succeeded), await hasher.VerifyAsync(password, first.Phc, true));
        Assert.Equal(new PasswordVerification(PasswordHashStatus.Rejected), await hasher.VerifyAsync(password + "x", first.Phc, true));
    }

    [Fact]
    public async Task UnknownDisabledAndMalformedCredentialsRunOneBoundedDerivationAndReturnTheSameFailure()
    {
        var operations = new List<(int Memory, int Passes)>();
        using var hasher = new PasswordHasher(PasswordHashSettings.Default, derive: (_, _, memory, passes, tag) =>
        {
            operations.Add((memory, passes));
            tag.AsSpan().Fill(8);
        });
        var valid = PhcString.Write(65_536, 3, Repeated(2, 16), Repeated(7, 32));
        const string password = "policy test password";

        var mismatch = await hasher.VerifyAsync(password, valid, true);
        var unknown = await hasher.VerifyAsync(password, null, false);
        var disabled = await hasher.VerifyAsync(password, valid, false);
        var malformed = await hasher.VerifyAsync(password, valid.Replace("65536", "262145", StringComparison.Ordinal), true);

        Assert.Equal(new PasswordVerification(PasswordHashStatus.Rejected), mismatch);
        Assert.Equal(mismatch, unknown);
        Assert.Equal(mismatch, disabled);
        Assert.Equal(mismatch, malformed);
        Assert.Equal(Enumerable.Repeat((65_536, 3), 4), operations);
    }

    [Fact]
    public async Task AWeakerSuccessfulHashNeedsRehashAndItsStoredCostsAreUsedForVerification()
    {
        var changed = false;
        using var hasher = new PasswordHasher(PasswordHashSettings.Default, derive: (_, _, memory, passes, tag) =>
        {
            changed = true;
            Assert.Equal(32_768, memory);
            Assert.Equal(2, passes);
            tag.AsSpan().Fill(7);
        });
        var stored = PhcString.Write(32_768, 2, Repeated(2, 16), Repeated(7, 32));

        var result = await hasher.VerifyAsync("policy test password", stored, true);

        Assert.True(changed);
        Assert.Equal(new PasswordVerification(PasswordHashStatus.Succeeded, NeedsRehash: true, 32_768, 2), result);
    }

    [Fact]
    public async Task ARehashNeverLowersACostDimensionBelowTheStoredOne()
    {
        var used = new List<(int Memory, int Passes)>();
        using var hasher = new PasswordHasher(PasswordHashSettings.Default, derive: (_, _, memory, passes, tag) => used.Add((memory, passes)));

        // Stored: more memory, fewer passes than configured (65536 KiB, 3 passes). Each dimension keeps the larger value.
        var rehash = await hasher.HashAsync("policy test password", CancellationToken.None, 131_072, 2);
        var above = await hasher.HashAsync("policy test password", CancellationToken.None, 1_000_000, 99);
        var plain = await hasher.HashAsync("policy test password");

        Assert.Equal([(131_072, 3), (PasswordHashSettings.DefaultMaximumMemoryKiB, PasswordHashSettings.DefaultMaximumPasses), (65_536, 3)], used);
        Assert.Contains("m=131072,t=3", rehash.Phc);
        Assert.All([rehash, above, plain], item => Assert.Equal(PasswordHashStatus.Succeeded, item.Status));
    }

    [Fact]
    public async Task HashQueueCapsWaitingWorkAndTimesOutAtTwoSeconds()
    {
        var clock = new FakeClock();
        using var guard = new HashGuard(1, clock);
        using var release = new ManualResetEventSlim();
        // The guard takes its slot synchronously before the work is queued to the thread pool, so the test does
        // not wait for the active item to start: that start depends on pool availability, not on the guard.
        var active = guard.RunAsync(() =>
        {
            release.Wait();
            return 1;
        }, CancellationToken.None).AsTask();
        try
        {
            var waiting = Enumerable.Range(0, 4)
                .Select(_ => guard.RunAsync(() => 2, CancellationToken.None).AsTask()).ToArray();

            Assert.Equal(4, clock.TimerCount);
            Assert.Equal(4, clock.CountTimersIn(TimeSpan.FromSeconds(2)));
            Assert.False((await guard.RunAsync(() => 2, CancellationToken.None)).Accepted);
            clock.Advance(TimeSpan.FromMilliseconds(1999));
            Assert.All(waiting, pending => Assert.False(pending.IsCompleted));
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.All(await Task.WhenAll(waiting), result => Assert.False(result.Accepted));
        }
        finally
        {
            release.Set();
            await active;
        }

        Assert.True((await guard.RunAsync(() => 2, CancellationToken.None)).Accepted);
    }

    private static byte[] Repeated(byte value, int count) => Enumerable.Repeat(value, count).ToArray();
}
