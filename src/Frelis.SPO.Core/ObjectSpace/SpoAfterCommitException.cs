using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Thrown by a commit that succeeded when one or more of its after-commit hooks (<c>OnSaved</c>, <c>OnDeleted</c>) threw (D-78, D-124).</summary>
/// <remarks>
/// <para>
/// The commit of a nested ObjectSpace throws it too, when a setter hook or a handler threw while its changes were merged into the parent:
/// the merge is complete and nothing was written to the database.
/// </para>
/// <para>
/// <b>The changes are committed.</b> This is the only exception of a commit that means so: every other one means nothing was written,
/// or, for <see cref="SpoCommitUncertainException"/>, that the outcome is unknown. Do not retry the commit because of it.
/// </para>
/// <para>
/// A hook that throws does not stop the others: every after-commit hook of the commit ran before this exception was thrown, and it is
/// thrown also when only one hook failed. <see cref="InnerExceptions"/> holds each hook's exception in the order they were thrown, and
/// <see cref="Exception.InnerException"/> is the first. The ObjectSpace stays usable, with its objects in their committed state. The
/// message names the number of failures only, never values. Experimental (D-64).
/// </para>
/// </remarks>
public sealed class SpoAfterCommitException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1087";

    internal SpoAfterCommitException(IReadOnlyList<Exception> failures, SpoCommitResult result)
        : this(failures, result, CoreMessages.ObjectSpaceAfterCommitHooksFailed(failures.Count))
    {
    }

    // The commit of a nested ObjectSpace says that its changes are in the parent, not in the database (card P1.F5b.2b).
    internal SpoAfterCommitException(IReadOnlyList<Exception> failures, SpoCommitResult result, string message)
        : base(message, failures[0])
    {
        InnerExceptions = [.. failures];
        Result = result;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The exception of every after-commit hook that threw, in the order they were thrown; never empty.</summary>
    public IReadOnlyList<Exception> InnerExceptions { get; }

    /// <summary>What the commit saved, the same instance <c>CommitChanges</c> would have returned; a bulk statement has none, so it is empty there (D-80).</summary>
    public SpoCommitResult Result { get; }
}
