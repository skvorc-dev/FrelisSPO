using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Frelis.SPO.Core.Files;

/// <summary>The type of content, decided by its bytes and never by its name (D-90, card P1.F5d.2).</summary>
/// <remarks>
/// A fixed list. A signature at the start wins over anything later in the content. Nothing is inflated: an Office Open XML file is told
/// from the names in the ZIP's central directory. SVG, HTML and other markup are neither images nor plain text.
/// </remarks>
internal static class ContentSniffer
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Gif = "image/gif";
    public const string Webp = "image/webp";
    public const string Bmp = "image/bmp";
    public const string Tiff = "image/tiff";
    public const string Pdf = "application/pdf";
    public const string Zip = "application/zip";
    public const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string Pptx = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
    public const string Text = "text/plain";
    public const string Binary = "application/octet-stream";

    private const int HeadLength = 4096;
    private const int EndRecordLength = 22;
    private const int MaxCommentLength = 65_535;
    private const int MaxEntries = 10_000;

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = Png, [".jpg"] = Jpeg, [".jpeg"] = Jpeg, [".jpe"] = Jpeg, [".gif"] = Gif, [".webp"] = Webp, [".bmp"] = Bmp,
        [".tif"] = Tiff, [".tiff"] = Tiff, [".pdf"] = Pdf, [".zip"] = Zip, [".docx"] = Docx, [".xlsx"] = Xlsx, [".pptx"] = Pptx,
        [".txt"] = Text, [".text"] = Text, [".log"] = Text, [".csv"] = Text, [".md"] = Text,
    };

    private static readonly string[] Markup = ["<!doctype html", "<html", "<svg", "<script"];

    public static bool IsImage(string type) => type.StartsWith("image/", StringComparison.Ordinal);

    /// <summary>Whether the extension of <paramref name="fileName"/> may name content of the detected type; an extension that is not on the list says nothing.</summary>
    public static bool NameFits(string fileName, string detected) =>
        !Extensions.TryGetValue(Path.GetExtension(fileName), out var named) || Fits(named, detected);

    /// <summary>Whether a media type the caller gave may name content of the detected type.</summary>
    public static bool TypeFits(string given, string detected)
    {
        var type = given.Split(';')[0].Trim().ToLowerInvariant();
        if (type == Binary || type.Length == 0)
            return true;
        if (IsActiveType(type))
            return false;
        if (detected == Text)
            return type.StartsWith("text/", StringComparison.Ordinal) && type != "text/html";
        // Content of no known type may carry any type that this list would have recognized from the bytes, if it were true.
        return detected == Binary ? !Extensions.ContainsValue(type) : Fits(type, detected);
    }

    /// <summary>
    /// Whether a stored file may take <paramref name="given"/> as its type: within the family of the type detected from its bytes at intake, and
    /// never a type a browser runs. With no detected type (a row from before it was stored) only the generic type fits.
    /// </summary>
    public static bool MayBeRenamed(string given, string? detected)
    {
        var type = given.Split(';')[0].Trim().ToLowerInvariant();
        if (IsActiveType(type))
            return false;
        return detected is null ? type == Binary : TypeFits(given, detected);
    }

    /// <summary>
    /// Whether a media type is one a browser runs or renders as a document (HTML, XML and its families such as SVG, scripts). A stored file never
    /// carries one: a page that serves a file with its stored type would otherwise run the content in the page's own origin.
    /// </summary>
    public static bool IsActiveType(string given)
    {
        var type = given.Split(';')[0].Trim().ToLowerInvariant();
        return type is "text/html" or "application/xhtml+xml" or "text/xml" or "application/xml"
            || type.EndsWith("+xml", StringComparison.Ordinal) || type.Contains("javascript", StringComparison.Ordinal)
            || type.Contains("ecmascript", StringComparison.Ordinal);
    }

    private static bool Fits(string named, string detected) => named == detected || (named == Zip && detected is Docx or Xlsx or Pptx);

    /// <summary>The type of <paramref name="content"/>, which must be seekable; its position is left anywhere.</summary>
    public static string Detect(Stream content)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(HeadLength);
        try
        {
            content.Position = 0;
            var head = buffer.AsSpan(0, content.ReadAtLeast(buffer.AsSpan(0, HeadLength), HeadLength, throwOnEndOfStream: false));
            if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
                return Png;
            if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
                return Jpeg;
            if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
                return Gif;
            if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8))
                return Webp;
            // "BM" alone starts ordinary text too: the size of the header behind it must be one that exists.
            if (head.Length >= 18 && head.StartsWith("BM"u8) && BinaryPrimitives.ReadUInt32LittleEndian(head[14..]) is 12 or 40 or 52 or 56 or 64 or 108 or 124)
                return Bmp;
            if (head.StartsWith((ReadOnlySpan<byte>)[0x49, 0x49, 0x2A, 0x00]) || head.StartsWith((ReadOnlySpan<byte>)[0x4D, 0x4D, 0x00, 0x2A]))
                return Tiff;
            if (head.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x03, 0x04]) || head.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x05, 0x06]))
                return ZipType(content);
            if (head[..Math.Min(head.Length, 1024)].IndexOf("%PDF-"u8) >= 0)
                return Pdf;
            return head.Length > 0 && !IsMarkup(head) && IsText(content, buffer) ? Text : Binary;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsMarkup(ReadOnlySpan<byte> head)
    {
        var start = Encoding.Latin1.GetString(head);
        if (start.StartsWith("ï»¿", StringComparison.Ordinal))
            start = start[3..];
        return start.AsSpan().TrimStart().StartsWith("<") || Markup.Any(mark => start.Contains(mark, StringComparison.OrdinalIgnoreCase));
    }

    // Valid UTF-8 from end to end, with no control character but the ones of layout; read in pieces.
    private static bool IsText(Stream content, byte[] buffer)
    {
        var decoder = new UTF8Encoding(false, throwOnInvalidBytes: true).GetDecoder();
        var chars = ArrayPool<char>.Shared.Rent(HeadLength + 4);
        try
        {
            content.Position = 0;
            int read;
            do
            {
                read = content.Read(buffer, 0, HeadLength);
                var count = decoder.GetChars(buffer, 0, read, chars, 0, flush: read == 0);
                for (var i = 0; i < count; i++)
                    if (chars[i] < ' ' && chars[i] is not ('\t' or '\n' or '\r' or '\f'))
                        return false;
            }
            while (read > 0);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
        }
    }

    // Only the end record and the central directory are read; a ZIP this cannot follow stays a plain ZIP.
    private static string ZipType(Stream content)
    {
        var length = content.Length;
        if (length < EndRecordLength)
            return Zip;
        var tail = new byte[(int)Math.Min(length, EndRecordLength + MaxCommentLength)];
        content.Position = length - tail.Length;
        content.ReadExactly(tail);
        var end = tail.AsSpan(0, tail.Length - EndRecordLength + 4).LastIndexOf((ReadOnlySpan<byte>)[0x50, 0x4B, 0x05, 0x06]);
        if (end < 0)
            return Zip;
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 10));
        long at = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        var contentTypes = false;
        string? office = null;
        Span<byte> record = stackalloc byte[46];
        Span<byte> name = stackalloc byte[19];
        for (var i = 0; i < Math.Min((int)entries, MaxEntries); i++)
        {
            if (at + record.Length > length)
                break;
            content.Position = at;
            content.ReadExactly(record);
            if (!record.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x01, 0x02]))
                break;
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(record[28..]);
            var start = name[..(int)Math.Min(Math.Min(nameLength, name.Length), length - content.Position)];
            content.ReadExactly(start);
            if (nameLength == 19 && start.SequenceEqual("[Content_Types].xml"u8))
                contentTypes = true;
            else if (start.StartsWith("word/"u8))
                office ??= Docx;
            else if (start.StartsWith("xl/"u8))
                office ??= Xlsx;
            else if (start.StartsWith("ppt/"u8))
                office ??= Pptx;
            at += record.Length + nameLength + BinaryPrimitives.ReadUInt16LittleEndian(record[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(record[32..]);
        }
        return contentTypes && office is not null ? office : Zip;
    }
}
