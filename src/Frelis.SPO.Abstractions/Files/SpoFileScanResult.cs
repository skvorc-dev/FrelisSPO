namespace Frelis.SPO.Abstractions.Files;

/// <summary>A scanner's answer (D-90, card P1.F5d.6).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoFileScanResult
{
    private SpoFileScanResult(string? reason) => Reason = reason;

    /// <summary>The content may be taken in.</summary>
    public static SpoFileScanResult Clean { get; } = new(null);

    /// <summary>The content is refused.</summary>
    /// <param name="reason">A short code of the scanner's own, of letters, digits, <c>.</c>, <c>-</c> and <c>_</c>; it reaches the exception, so it holds no content and no name.</param>
    /// <returns>The refusal.</returns>
    /// <exception cref="ArgumentException">The code is empty, longer than 64 characters or holds another character.</exception>
    public static SpoFileScanResult Rejected(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Length > 64 || !reason.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new ArgumentException("A reason is at most 64 letters, digits, '.', '-' or '_'.", nameof(reason));
        return new SpoFileScanResult(reason);
    }

    /// <summary>Why the content is refused, or null when it is clean.</summary>
    public string? Reason { get; }
}
