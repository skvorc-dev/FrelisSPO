using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Frelis.SPO.Core.Remote;

/// <summary>Reads and writes middle-tier messages with <see cref="SpoWireJsonContext"/>; every read failure is the one typed error.</summary>
internal static class SpoWireJson
{
    /// <summary>Reads a message body.</summary>
    /// <exception cref="SpoWireException">The body is not valid JSON, has an unknown or missing member, a wrong discriminator, or is <c>null</c> (SPO1200).</exception>
    public static T Read<T>(ReadOnlySpan<byte> utf8, JsonTypeInfo<T> typeInfo)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            return JsonSerializer.Deserialize(utf8, typeInfo) ?? throw SpoWireException.MessageInvalid();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            // NotSupportedException: an abstract message type (a read or change entry) without its discriminator.
            throw SpoWireException.MessageInvalid(e);
        }
    }

    /// <summary>Reads a message body from a stream.</summary>
    /// <exception cref="SpoWireException">As <see cref="Read{T}(ReadOnlySpan{byte}, JsonTypeInfo{T})"/>.</exception>
    public static async ValueTask<T> ReadAsync<T>(Stream utf8, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            return await JsonSerializer.DeserializeAsync(utf8, typeInfo, cancellationToken).ConfigureAwait(false) ?? throw SpoWireException.MessageInvalid();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            // NotSupportedException: an abstract message type (a read or change entry) without its discriminator.
            throw SpoWireException.MessageInvalid(e);
        }
    }

    /// <summary>Writes a message as UTF-8 JSON.</summary>
    /// <exception cref="SpoWireException">A value has no wire form (SPO1200).</exception>
    public static byte[] Write<T>(T message, JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return JsonSerializer.SerializeToUtf8Bytes(message, typeInfo);
    }
}
