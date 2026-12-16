using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// What the middle tier's log says about a failure (card P1.INNER): the types of the exception and its inner exceptions, FrankenSPO's code and
/// the stack traces. Never an exception object or a message: a provider's error text, at any depth, may quote a value.
/// </summary>
internal static class FailureLog
{
    /// <summary>The type names, the outermost first.</summary>
    public static string Types(Exception failure) => string.Join(" > ", Chain(failure).Select(static e => e.GetType().FullName));

    /// <summary>The first code of FrankenSPO in the chain, or "none".</summary>
    public static string Code(Exception failure) => Chain(failure).Select(SpoErrorCode.Of).FirstOrDefault(static c => c is not null) ?? "none";

    /// <summary>The stack traces, the outermost first: methods, files and lines only.</summary>
    public static string Stack(Exception failure) =>
        string.Join(Environment.NewLine + "--- inner ---" + Environment.NewLine, Chain(failure).Select(static e => e.StackTrace));

    private static IEnumerable<Exception> Chain(Exception failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
            yield return current;
    }
}
