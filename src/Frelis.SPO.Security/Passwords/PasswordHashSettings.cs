namespace Frelis.SPO.Security.Passwords;

internal sealed record PasswordHashSettings(int MemoryKiB, int Passes, int MaximumMemoryKiB, int MaximumPasses, int Concurrency)
{
    // OWASP minimum for one-lane Argon2id verification; newly stored credentials meet the configured model costs.
    internal const int MinimumAcceptedMemoryKiB = 19 * 1024;
    internal const int MinimumAcceptedPasses = 2;

    internal const int DefaultMemoryKiB = 64 * 1024;
    internal const int DefaultPasses = 3;
    internal const int DefaultMaximumMemoryKiB = 256 * 1024;
    internal const int DefaultMaximumPasses = 10;

    internal static PasswordHashSettings Default { get; } = new(DefaultMemoryKiB, DefaultPasses,
        DefaultMaximumMemoryKiB, DefaultMaximumPasses, Environment.ProcessorCount);

    internal bool IsValid =>
        MemoryKiB >= DefaultMemoryKiB && MaximumMemoryKiB >= MemoryKiB && MaximumMemoryKiB <= DefaultMaximumMemoryKiB
        && Passes >= DefaultPasses && MaximumPasses >= Passes && MaximumPasses <= DefaultMaximumPasses
        && Concurrency >= 1 && Concurrency <= int.MaxValue / 4;
}
