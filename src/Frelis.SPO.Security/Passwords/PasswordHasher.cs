using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Security.Passwords.Argon2Port;

namespace Frelis.SPO.Security.Passwords;

internal enum PasswordHashStatus
{
    Rejected,
    Succeeded,
    Busy,
}

internal readonly record struct PasswordHashResult(PasswordHashStatus Status, string? Phc = null);
internal readonly record struct PasswordVerification(PasswordHashStatus Status, bool NeedsRehash = false, int StoredMemoryKiB = 0, int StoredPasses = 0);

internal sealed class PasswordHasher(PasswordHashSettings settings, TimeProvider? clock = null,
    Action<byte[], byte[], int, int, byte[]>? derive = null) : IDisposable
{
    private static readonly byte[] DummySalt = RandomNumberGenerator.GetBytes(PhcString.SaltLength);
    private readonly HashGuard guard = new(settings.Concurrency, clock);

    /// <summary>Hashes with the configured costs; a rehash passes the stored costs as floors, so it never lowers either dimension.</summary>
    internal async ValueTask<PasswordHashResult> HashAsync(string password, CancellationToken cancellationToken = default,
        int floorMemoryKiB = 0, int floorPasses = 0)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SpoPasswordPolicy.CanEncode(password))
            return new(PasswordHashStatus.Rejected);
        var (accepted, value) = await guard.RunAsync(() => Hash(password,
            Math.Min(Math.Max(settings.MemoryKiB, floorMemoryKiB), settings.MaximumMemoryKiB),
            Math.Min(Math.Max(settings.Passes, floorPasses), settings.MaximumPasses)), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return accepted ? new(PasswordHashStatus.Succeeded, value) : new(PasswordHashStatus.Busy);
    }

    internal async ValueTask<PasswordVerification> VerifyAsync(string password, string? storedHash, bool canUsePassword,
        CancellationToken cancellationToken = default)
    {
        var (accepted, value) = await guard.RunAsync(() => Verify(password, storedHash, canUsePassword), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return accepted ? value : new(PasswordHashStatus.Busy);
    }

    private string Hash(string password, int memoryKiB, int passes)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var salt = RandomNumberGenerator.GetBytes(PhcString.SaltLength);
        var tag = new byte[PhcString.TagLength];
        try
        {
            Derive(passwordBytes, salt, memoryKiB, passes, tag);
            return PhcString.Write(memoryKiB, passes, salt, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    private PasswordVerification Verify(string password, string? storedHash, bool canUsePassword)
    {
        var canEncode = SpoPasswordPolicy.CanEncode(password);
        var passwordBytes = canEncode ? Encoding.UTF8.GetBytes(password) : [];
        var salt = new byte[PhcString.SaltLength];
        var expected = new byte[PhcString.TagLength];
        var actual = new byte[PhcString.TagLength];
        try
        {
            var validHash = PhcString.TryRead(storedHash.AsSpan(), settings, salt, expected, out var memoryKiB, out var passes);
            var usable = canEncode && canUsePassword && validHash;
            Derive(passwordBytes, usable ? salt : DummySalt, usable ? memoryKiB : settings.MemoryKiB,
                usable ? passes : settings.Passes, actual);
            var matches = CryptographicOperations.FixedTimeEquals(actual, expected);
            return matches && usable
                ? (memoryKiB < settings.MemoryKiB || passes < settings.Passes
                    ? new(PasswordHashStatus.Succeeded, true, memoryKiB, passes)
                    : new(PasswordHashStatus.Succeeded))
                : new(PasswordHashStatus.Rejected);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(expected);
            CryptographicOperations.ZeroMemory(actual);
        }
    }

    private void Derive(byte[] password, byte[] salt, int memoryKiB, int passes, byte[] result)
    {
        if (derive is not null)
        {
            derive(password, salt, memoryKiB, passes, result);
            return;
        }

        var generator = new Argon2BytesGenerator();
        generator.Init(new Argon2Parameters(memoryKiB, passes, 1, salt));
        generator.GenerateBytes(password, result);
    }

    public void Dispose() => guard.Dispose();
}
