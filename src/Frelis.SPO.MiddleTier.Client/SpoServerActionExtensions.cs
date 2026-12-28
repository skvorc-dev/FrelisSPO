using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Client.Resources;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>Calls the named server actions of a middle-tier server (D-164, card P1.F26.11).</summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SpoServerActionExtensions
{
    /// <summary>Runs a named server action and returns its result.</summary>
    /// <typeparam name="TArgs">The arguments, a type of <paramref name="jsonContext"/>.</typeparam>
    /// <typeparam name="TResult">The result, a type of <paramref name="jsonContext"/>.</typeparam>
    /// <param name="factory">The client's factory.</param>
    /// <param name="name">The action's name as the server mapped it.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="jsonContext">The source-generated JSON context that holds <typeparamref name="TArgs"/> and <typeparamref name="TResult"/>; the same types as the server's.</param>
    /// <param name="options">The request ID and companies; null for a new request ID and no companies.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The action's result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> or <paramref name="jsonContext"/> is null.</exception>
    /// <exception cref="ArgumentException">The name is not a valid action name, the request ID is not a UUIDv7, or a type is not in the context.</exception>
    /// <exception cref="Frelis.SPO.Abstractions.Exceptions.SpoAccessDeniedException">The action is unknown, or the caller is outside its policy; both
    /// answer the same (<c>SPO1168</c>), so a caller cannot tell which.</exception>
    /// <exception cref="SpoMiddleTierClientException">The server refused the request itself with its code, or could not be reached (<c>SPO1244</c>).</exception>
    /// <remarks>
    /// <para>The request carries the model fingerprint, request ID, companies and bearer token. A cancellation requested by the caller stops automatic retries.
    /// When the answer is lost (a dropped connection, a timeout, an answer that is not the server's), the same request is sent once more with the same
    /// request ID: an action that ran answers its stored result without running again, and one that did not run runs now. When the repeat is lost
    /// too, <c>SPO1244</c> is thrown; calling again with <see cref="SpoServerActionOptions.RequestId"/> set to the same ID settles it the same way,
    /// within the server's retention time.</para>
    /// <para>Errors of the action's own ObjectSpace (a concurrency conflict, a hook's rejection, a lock timeout, a denied write) arrive as the
    /// exception types a local ObjectSpace throws; the action rolled back.</para>
    /// </remarks>
    public static async Task<TResult> RunServerActionAsync<TArgs, TResult>(this SpoMiddleTierObjectSpaceFactory factory, string name, TArgs args,
        JsonSerializerContext jsonContext, SpoServerActionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(jsonContext);
        if (!IsValidName(name))
            throw new ArgumentException(ClientMessages.ActionNameInvalid, nameof(name));
        options ??= new SpoServerActionOptions();
        var requestId = options.RequestId ?? SpoGuid.NewVersion7();
        if (requestId.Version != 7)
            throw new ArgumentException(ClientMessages.ActionRequestIdInvalid, nameof(options));
        var argsInfo = TypeInfo<TArgs>(jsonContext);
        var resultInfo = TypeInfo<TResult>(jsonContext);

        var body = JsonSerializer.SerializeToUtf8Bytes(args, argsInfo);
        var operations = factory.Operations(options.CompanyIds);
        var route = SpoWireProtocol.ActionRoutePrefix + name;
        // The answer is read inside the attempt: a 2xx whose body is not the result's JSON (a proxy page) is a lost answer, repeated once under the
        // same request ID like a cut one (card P1.F26.37).
        async ValueTask<TResult> AttemptAsync()
        {
            var answer = await operations.PostAsync(route, requestId, body, cancellationToken).ConfigureAwait(false);
            try
            {
                return JsonSerializer.Deserialize(answer, resultInfo)!; // Safe: a null result is the handler's own null, returned as is.
            }
            catch (Exception e) when (e is JsonException or NotSupportedException)
            {
                throw new UnparsableAnswerException(e);
            }
        }

        try
        {
            return await AttemptAsync().ConfigureAwait(false);
        }
        catch (Exception lost) when (IsLost(lost, cancellationToken))
        {
            // The same request ID again: the server's request log answers an action that ran with its stored result.
            try
            {
                return await AttemptAsync().ConfigureAwait(false);
            }
            catch (Exception again) when (IsLost(again, cancellationToken))
            {
                throw SpoMiddleTierClientException.Unreached(again is TransportException or UnparsableAnswerException ? again.InnerException : again);
            }
        }
    }

    private sealed class UnparsableAnswerException(Exception inner) : Exception(null, inner);

    // A broken connection, a cut or unparsable answer, a timeout (ours or the server's SPO1214), the server's uncertain commit (SPO1014: its marker
    // answers a repeat) or a non-protocol answer; never once the caller's own token is cancelled.
    private static bool IsLost(Exception e, CancellationToken cancellationToken) => !cancellationToken.IsCancellationRequested && e switch
    {
        TransportException or UnparsableAnswerException => true,
        SpoMiddleTierClientException { Code: SpoMiddleTierClientException.Unreachable or "SPO1214" or Frelis.SPO.Core.ObjectSpace.SpoCommitUncertainException.ErrorCode } => true,
        _ => false,
    };

    private static JsonTypeInfo<T> TypeInfo<T>(JsonSerializerContext context) =>
        context.GetTypeInfo(typeof(T)) as JsonTypeInfo<T> ?? throw new ArgumentException(ClientMessages.ActionTypeUnknown(typeof(T).Name), nameof(context));

    // The server's rule, ^[A-Za-z][A-Za-z0-9_.-]{0,63}$, checked before anything is sent.
    private static bool IsValidName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !char.IsAsciiLetter(name[0]))
            return false;
        for (var i = 1; i < name.Length; i++)
            if (!char.IsAsciiLetterOrDigit(name[i]) && name[i] is not ('_' or '.' or '-'))
                return false;
        return true;
    }
}
