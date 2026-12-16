using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// What the middle tier's log says about a failure (card P1.INNER): the types of the exception and its inner exceptions, FrankenSPO's code and
/// the stack traces. Never an exception object or a message: a provider's error text, at any depth, may quote a value.
/// </summary>
internal static class FailureLog
{
    /// <summary>The type names in depth-first order, with aggregate branches in their original order.</summary>
    public static string Types(Exception failure) => string.Join(" > ", Traverse(failure).Select(static e => e.GetType().FullName));

    /// <summary>The first recognized FrankenSPO code in traversal order, or "none".</summary>
    public static string Code(Exception failure) => Traverse(failure).Select(SpoErrorCode.Of).FirstOrDefault(static c => c is not null) ?? "none";

    /// <summary>The stack traces in traversal order: methods, files and lines only.</summary>
    public static string Stack(Exception failure) =>
        string.Join(Environment.NewLine + "--- inner ---" + Environment.NewLine, Traverse(failure).Select(static e => e.StackTrace));

    private static IEnumerable<Exception> Traverse(Exception failure)
    {
        var pending = new Stack<Exception>();
        pending.Push(failure);
        while (pending.TryPop(out var current))
        {
            yield return current;
            if (current is AggregateException aggregate)
            {
                for (var index = aggregate.InnerExceptions.Count - 1; index >= 0; index--)
                    pending.Push(aggregate.InnerExceptions[index]);
            }
            else if (current.InnerException is { } inner)
            {
                pending.Push(inner);
            }
        }
    }
}
