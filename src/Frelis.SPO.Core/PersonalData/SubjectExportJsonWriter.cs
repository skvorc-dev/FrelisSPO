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

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
    };

    public static async Task WriteAsync(Stream stream, SubjectExportContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(content);

        await using var writer = new Utf8JsonWriter(stream, WriterOptions);
        WriteHeader(writer, content);

        writer.WriteStartArray("rows");
        for (var i = 0; i < content.Rows.Count; i++)
        {
            WriteRow(writer, content.Rows[i]);
            if (writer.BytesPending >= FlushThresholdBytes)
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        writer.WriteEndArray();

        writer.WriteStartArray("links");
        for (var i = 0; i < content.Links.Count; i++)
        {
            WriteLink(writer, content.Links[i]);
            if (writer.BytesPending >= FlushThresholdBytes)
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        writer.WriteEndArray();

        writer.WriteStartArray("references");
        for (var i = 0; i < content.References.Count; i++)
        {
            WriteReference(writer, content.References[i]);
            if (writer.BytesPending >= FlushThresholdBytes)
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        writer.WriteEndArray();

        writer.WriteEndObject();
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static void Write(Stream stream, SubjectExportContent content)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(content);

        using var writer = new Utf8JsonWriter(stream, WriterOptions);
        WriteHeader(writer, content);

        writer.WriteStartArray("rows");
        for (var i = 0; i < content.Rows.Count; i++)
        {
            WriteRow(writer, content.Rows[i]);
            if (writer.BytesPending >= FlushThresholdBytes)
                writer.Flush();
        }
        writer.WriteEndArray();

        writer.WriteStartArray("links");
        for (var i = 0; i < content.Links.Count; i++)
        {
            WriteLink(writer, content.Links[i]);
            if (writer.BytesPending >= FlushThresholdBytes)
                writer.Flush();
        }
        writer.WriteEndArray();

        writer.WriteStartArray("references");
        for (var i = 0; i < content.References.Count; i++)
        {
            WriteReference(writer, content.References[i]);
            if (writer.BytesPending >= FlushThresholdBytes)
                writer.Flush();
        }
        writer.WriteEndArray();

        writer.WriteEndObject();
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
