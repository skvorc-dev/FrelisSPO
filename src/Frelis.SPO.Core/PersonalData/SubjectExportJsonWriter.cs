using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Streams a <see cref="SubjectExportContent"/> as versioned UTF-8 JSON (no BOM, indented) using <see cref="Utf8JsonWriter"/>
/// without reflection (D-94, card P1.F17.3b). Flushes periodically so memory stays bounded regardless of row count.
/// </summary>
internal static class SubjectExportJsonWriter
{
    public const string FormatName = "frelis.spo.subject-export";
    public const int FormatVersion = 1;
    private const int FlushThresholdBytes = 16 * 1024;
    private const int FileChunkBytes = 48 * 1024;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
    };

    public static Task WriteAsync(Stream stream, SubjectExportContent content, CancellationToken cancellationToken = default) =>
        WriteCoreAsync(true, stream, content, cancellationToken);

    public static void Write(Stream stream, SubjectExportContent content) =>
        WriteCoreAsync(false, stream, content, CancellationToken.None).GetAwaiter().GetResult();

    internal static async Task WriteCoreAsync(bool async, Stream stream, SubjectExportContent content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(content);

        var writer = new Utf8JsonWriter(stream, WriterOptions);
        try
        {
            WriteHeader(writer, content);
            await WriteArrayAsync(async, writer, "rows", content.Rows, WriteRow, ct).ConfigureAwait(false);
            await WriteArrayAsync(async, writer, "links", content.Links, WriteLink, ct).ConfigureAwait(false);
            await WriteArrayAsync(async, writer, "references", content.References, WriteReference, ct).ConfigureAwait(false);
            if (content.Files.Count > 0)
                await WriteFilesAsync(async, writer, content.Files, ct).ConfigureAwait(false);
            if (content.ReadHistory is { } history)
            {
                await WriteArrayAsync(async, writer, "reads", history.Entries, WriteRead, ct).ConfigureAwait(false);
                writer.WriteBoolean("readsTruncated", history.Truncated);
            }
            writer.WriteEndObject();
            await FlushAsync(async, writer, ct).ConfigureAwait(false);
        }
        finally
        {
            if (async)
                await writer.DisposeAsync().ConfigureAwait(false);
            else
                writer.Dispose();
        }
    }

    private static async ValueTask WriteArrayAsync<T>(
        bool async, Utf8JsonWriter writer, string name, IReadOnlyList<T> items, Action<Utf8JsonWriter, T> write, CancellationToken ct)
    {
        writer.WriteStartArray(name);
        for (var i = 0; i < items.Count; i++)
        {
            write(writer, items[i]);
            if (writer.BytesPending >= FlushThresholdBytes)
                await FlushAsync(async, writer, ct).ConfigureAwait(false);
        }
        writer.WriteEndArray();
    }

    private static async ValueTask WriteFilesAsync(bool async, Utf8JsonWriter writer, IReadOnlyList<ExportFile> files, CancellationToken ct)
    {
        byte[]? buffer = null;
        writer.WriteStartArray("files");
        try
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                writer.WriteStartObject();
                writer.WriteString("id", file.Id);
                writer.WriteString("type", file.Type);
                writer.WriteStartObject("owner");
                writer.WriteString("type", file.Owner.Type);
                writer.WriteString("key", file.Owner.Key);
                writer.WriteEndObject();
                writer.WriteString("member", file.Member);
                writer.WriteString("name", file.Name);
                writer.WriteString("mimeType", file.MimeType);
                writer.WriteNumber("size", file.Size);
                writer.WriteString("sha256", Convert.ToHexStringLower(file.Sha256));
                if (file.Width is { } width && file.Height is { } height)
                {
                    writer.WriteNumber("width", width);
                    writer.WriteNumber("height", height);
                }
                writer.WriteBoolean("withheld", file.Withheld);
                if (file.OpenContent is { } open)
                {
                    buffer ??= ArrayPool<byte>.Shared.Rent(FileChunkBytes);
                    await WriteFileContentAsync(async, writer, open, buffer, ct).ConfigureAwait(false);
                }
                writer.WriteEndObject();
                if (writer.BytesPending >= FlushThresholdBytes)
                    await FlushAsync(async, writer, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (buffer is not null)
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
        writer.WriteEndArray();
    }

    private static async ValueTask WriteFileContentAsync(
        bool async, Utf8JsonWriter writer, Func<bool, CancellationToken, ValueTask<Stream>> open, byte[] buffer, CancellationToken ct)
    {
        var stream = await open(async, ct).ConfigureAwait(false);
        try
        {
            writer.WriteStartArray("content");
            var bytes = buffer.AsMemory(0, FileChunkBytes);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var count = async
                    ? await stream.ReadAtLeastAsync(bytes, FileChunkBytes, throwOnEndOfStream: false, ct).ConfigureAwait(false)
                    : stream.ReadAtLeast(bytes.Span, FileChunkBytes, throwOnEndOfStream: false);
                if (count == 0)
                    break;
                writer.WriteBase64StringValue(bytes.Span[..count]);
                await FlushAsync(async, writer, ct).ConfigureAwait(false);
            }
            writer.WriteEndArray();
        }
        finally
        {
            if (async)
                await stream.DisposeAsync().ConfigureAwait(false);
            else
                stream.Dispose();
        }
    }

    private static void WriteRead(Utf8JsonWriter writer, Frelis.SPO.Abstractions.Audit.SpoAuditReadEntry entry)
    {
        writer.WriteStartObject();
        writer.WriteString("id", entry.Id);
        writer.WriteString("at", FormatUtc(new DateTimeOffset(entry.OccurredAtUtc, TimeSpan.Zero)));
        writer.WriteString("actor", entry.Actor);
        writer.WriteString("type", entry.EntityName);
        if (entry.KeysTruncated)
            writer.WriteBoolean("keysTruncated", true);
        writer.WriteEndObject();
    }

    private static async ValueTask FlushAsync(bool async, Utf8JsonWriter writer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (async)
            await writer.FlushAsync(ct).ConfigureAwait(false);
        else
            writer.Flush();
    }

    private static void WriteHeader(Utf8JsonWriter writer, SubjectExportContent content)
    {
        writer.WriteStartObject();
        writer.WriteString("format", FormatName);
        writer.WriteNumber("version", FormatVersion);

        writer.WriteStartObject("subject");
        writer.WriteString("type", content.SubjectType);
        writer.WriteString("key", content.SubjectKey);
        writer.WriteEndObject();

        writer.WriteString("exportedAt", FormatUtc(content.ExportedAt));

        writer.WriteStartObject("state");
        writer.WriteString("value", content.State.Value);
        if (content.State.At is { } at)
            writer.WriteString("at", FormatUtc(at));
        else
            writer.WriteNull("at");
        writer.WriteEndObject();
    }

    private static void WriteRow(Utf8JsonWriter writer, ExportRow row)
    {
        writer.WriteStartObject();
        writer.WriteString("type", row.Type);
        writer.WriteString("key", row.Key);
        writer.WriteString("role", row.Role);

        writer.WriteStartArray("paths");
        for (var i = 0; i < row.Paths.Count; i++)
            writer.WriteStringValue(row.Paths[i]);
        writer.WriteEndArray();

        writer.WriteStartArray("fields");
        for (var i = 0; i < row.Fields.Count; i++)
            WriteField(writer, row.Fields[i]);
        writer.WriteEndArray();

        writer.WriteEndObject();
    }

    private static void WriteField(Utf8JsonWriter writer, ExportField field)
    {
        writer.WriteStartObject();
        writer.WriteString("name", field.Name);
        writer.WriteString("kind", field.Kind);

        if (string.Equals(field.Kind, "reference", StringComparison.Ordinal))
        {
            if (field.Ref is { } r)
            {
                writer.WriteStartObject("ref");
                writer.WriteString("type", r.Type);
                writer.WriteString("key", r.Key);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNull("ref");
            }
        }
        else
        {
            writer.WritePropertyName("value");
            SpoWireValue.From(field.Value).WriteTo(writer);
            writer.WriteBoolean("erased", field.IsErased);
        }

        if (field.Purpose is not null)
            writer.WriteString("purpose", field.Purpose);
        if (field.LegalBasis is not null)
            writer.WriteString("legalBasis", field.LegalBasis);
        if (field.Retention is { } retention)
        {
            writer.WriteStartObject("retention");
            writer.WriteString("period", retention.Period);
            writer.WriteString("source", retention.Source);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteLink(Utf8JsonWriter writer, ExportLink link)
    {
        writer.WriteStartObject();
        writer.WriteString("association", link.Association);
        writer.WriteStartObject("first");
        writer.WriteString("type", link.First.Type);
        writer.WriteString("key", link.First.Key);
        writer.WriteEndObject();
        writer.WriteStartObject("second");
        writer.WriteString("type", link.Second.Type);
        writer.WriteString("key", link.Second.Key);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteReference(Utf8JsonWriter writer, ExportReference reference)
    {
        writer.WriteStartObject();
        writer.WriteString("type", reference.Type);
        writer.WriteString("key", reference.Key);
        writer.WriteString("via", reference.Via);
        writer.WriteEndObject();
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(SpoWireValue.DateTimeOffsetUtcFormat, CultureInfo.InvariantCulture);
}
