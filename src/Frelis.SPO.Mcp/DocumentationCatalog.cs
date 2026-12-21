using System.Reflection;

namespace Frelis.SPO.Mcp;

internal sealed class DocumentationCatalog
{
    internal const int MaximumQueryLength = 200;
    internal const int MaximumPageIdLength = 120;

    private const int MaximumResults = 8;
    private const int ExcerptLength = 200;
    private const string ResourcePrefix = "McpDocs/";
    private const string SiteUrl = "https://spo.frelis.dev/";

    private readonly Dictionary<string, Page> pages;

    private DocumentationCatalog(IEnumerable<Page> pages)
    {
        this.pages = pages.ToDictionary(page => page.Id, StringComparer.Ordinal);
    }

    internal static DocumentationCatalog Load()
    {
        var assembly = typeof(DocumentationCatalog).Assembly;
        var pages = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(name => ReadPage(assembly, name))
            .ToArray();
        if (pages.Length == 0)
            throw new InvalidOperationException("The MCP package does not contain documentation.");
        return new DocumentationCatalog(pages);
    }

    internal string Search(string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var matches = pages.Values
            .Where(page => terms.All(term => page.Markdown.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(page => terms.Count(term => page.Title.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(page => page.Id, StringComparer.Ordinal)
            .Take(MaximumResults)
            .Select(page => $"[{page.Title}]({page.Url}) ({page.Id})\n{Excerpt(page.Markdown, terms[0])}")
            .ToArray();
        return matches.Length == 0 ? "No documentation pages match." : string.Join("\n\n", matches);
    }

    internal string? Fetch(string id) =>
        pages.TryGetValue(id, out var page) ? $"{page.Url}\n\n{page.Markdown}" : null;

    private static Page ReadPage(Assembly assembly, string name)
    {
        using var resource = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("An embedded documentation page could not be opened.");
        using var reader = new StreamReader(resource);
        var markdown = reader.ReadToEnd().ReplaceLineEndings("\n");
        if (markdown.StartsWith("---\n", StringComparison.Ordinal))
        {
            var endOfFrontMatter = markdown.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (endOfFrontMatter >= 0)
                markdown = markdown[(endOfFrontMatter + 5)..];
        }

        markdown = markdown.Trim();
        var id = name[ResourcePrefix.Length..^".md".Length].Replace('\\', '/');
        var title = markdown.Split('\n').FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal))?[2..] ?? id;
        var urlPath = string.Join('/', id.Split('/').Select(Uri.EscapeDataString));
        return new Page(id, title, SiteUrl + urlPath + ".html", markdown);
    }

    private static string Excerpt(string markdown, string term)
    {
        int match = markdown.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        int start = Math.Max(0, match - 45);
        int end = Math.Min(markdown.Length, Math.Max(start + ExcerptLength, match + term.Length));
        var prefix = start > 0 ? "…" : "";
        var suffix = end < markdown.Length ? "…" : "";
        return prefix + markdown[start..end].ReplaceLineEndings(" ").Trim() + suffix;
    }

    private sealed record Page(string Id, string Title, string Url, string Markdown);
}
