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
internal readonly record struct PasswordVerification(PasswordHashStatus Status, bool NeedsRehash = false);

internal sealed class PasswordHasher(PasswordHashSettings settings, TimeProvider? clock = null,
    Action<byte[], byte[], int, int, byte[]>? derive = null) : IDisposable
{
    private static readonly byte[] DummySalt = RandomNumberGenerator.GetBytes(PhcString.SaltLength);
    private readonly HashGuard guard = new(settings.Concurrency, clock);

    internal async ValueTask<PasswordHashResult> HashAsync(string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SpoPasswordPolicy.CanEncode(password))
            return new(PasswordHashStatus.Rejected);
        var (accepted, value) = await guard.RunAsync(() => Hash(password), cancellationToken).ConfigureAwait(false);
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

    private string Hash(string password)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var salt = RandomNumberGenerator.GetBytes(PhcString.SaltLength);
        var tag = new byte[PhcString.TagLength];
        try
        {
            Derive(passwordBytes, salt, settings.MemoryKiB, settings.Passes, tag);
            return PhcString.Write(settings.MemoryKiB, settings.Passes, salt, tag);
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
                ? new(PasswordHashStatus.Succeeded, memoryKiB < settings.MemoryKiB || passes < settings.Passes)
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
