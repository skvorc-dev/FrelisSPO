using System.Globalization;
using Microsoft.Extensions.Configuration;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Hosting.Resources;

namespace Frelis.SPO.Hosting;

/// <summary>
/// Reads the section <c>Spo:Files</c> by hand (D-85, card P1.F5d.13), as <see cref="SpoConfigurationReader"/> reads the rest: keys ignore
/// case, a key it does not know is an error, and no message shows a value. The keys: <c>SoftDelete:File</c>, <c>SoftDelete:Image</c>,
/// <c>Versioning:File</c>, <c>Versioning:Image</c>, <c>MaxSize</c>, <c>MaxPixels</c>, <c>AllowedTypes</c>, <c>StagingRoot</c> and
/// <c>Stores:&lt;name&gt;:Root</c>, where the name is a member of the application's store enum.
/// </summary>
internal static class SpoFilesConfigurationReader
{
    internal const string Section = "Files";

    /// <summary>The configuration of <paramref name="files"/>; <paramref name="storeNames"/> are the members of the application's store enum.</summary>
    public static FileConfiguration Read(IConfigurationSection files, IReadOnlyList<string> storeNames)
    {
        if (files.Value is { Length: > 0 })
            throw Invalid(files.Path, HostingMessages.SectionExpected);
        var result = new FileConfiguration();
        foreach (var child in files.GetChildren())
        {
            result = Is(child, "SoftDelete") ? Switches(child, result, soft: true)
                : Is(child, "Versioning") ? Switches(child, result, soft: false)
                : Is(child, "MaxSize") ? result with { MaxSize = Size(child) }
                : Is(child, "MaxPixels") ? result with { MaxPixels = Pixels(child) }
                : Is(child, "AllowedTypes") ? result with { AllowedTypes = Types(child) }
                : Is(child, "StagingRoot") ? result with { StagingRoot = Folder(child) }
                : Is(child, "Stores") ? result with { Stores = Stores(child, storeNames) }
                : throw Unknown(child.Path);
        }
        return result;
    }

    private static FileConfiguration Switches(IConfigurationSection section, FileConfiguration result, bool soft)
    {
        if (section.Value is { Length: > 0 })
            throw Invalid(section.Path, HostingMessages.SectionExpected);
        foreach (var child in section.GetChildren())
        {
            // The key is checked before its value, so a typo is named as one.
            if (!Is(child, "File") && !Is(child, "Image"))
                throw Unknown(child.Path);
            var on = Flag(child);
            result = (Is(child, "File"), soft) switch
            {
                (true, true) => result with { FileSoftDelete = on },
                (true, false) => result with { FileVersioning = on },
                (false, true) => result with { ImageSoftDelete = on },
                (false, false) => result with { ImageVersioning = on },
            };
        }
        return result;
    }

    private static (string Name, string Root)[] Stores(IConfigurationSection section, IReadOnlyList<string> storeNames)
    {
        if (section.Value is { Length: > 0 })
            throw Invalid(section.Path, HostingMessages.SectionExpected);
        var stores = new List<(string, string)>();
        foreach (var store in section.GetChildren())
        {
            var name = storeNames.FirstOrDefault(n => string.Equals(n, store.Key, StringComparison.OrdinalIgnoreCase)) ?? throw Unknown(store.Path);
            if (store.Value is { Length: > 0 })
                throw Invalid(store.Path, HostingMessages.SectionExpected);
            string? root = null;
            foreach (var part in store.GetChildren())
                root = Is(part, "Root") ? Folder(part) : throw Unknown(part.Path);
            if (root is not null)
                stores.Add((name, root));
        }
        return [.. stores];
    }

    private static bool Is(IConfigurationSection section, string key) => string.Equals(section.Key, key, StringComparison.OrdinalIgnoreCase);

    // A key that holds a section where a value belongs is reported as that section's first key, as the main reader does.
    private static string? Text(IConfigurationSection section) =>
        section.GetChildren().FirstOrDefault() is { } nested ? throw Unknown(nested.Path) : section.Value is { Length: > 0 } value ? value.Trim() : null;

    private static bool Flag(IConfigurationSection section) =>
        bool.TryParse(Text(section), out var flag) ? flag : throw Invalid(section.Path, "true, false");

    private static long Size(IConfigurationSection section)
    {
        try
        {
            return FileLimits.ParseSize(Text(section) ?? string.Empty);
        }
        catch (ArgumentException)
        {
            throw Invalid(section.Path, HostingMessages.FileSizeExpected);
        }
    }

    private static long Pixels(IConfigurationSection section) =>
        long.TryParse(Text(section), NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) && pixels >= 1
            ? pixels
            : throw Invalid(section.Path, HostingMessages.PositiveNumberExpected);

    // A list of media types, or a single one as an environment variable gives it.
    private static string[] Types(IConfigurationSection section)
    {
        string[] items = section.Value is { Length: > 0 } single ? [single.Trim()] : [.. section.GetChildren().Select(item => Text(item) ?? string.Empty)];
        try
        {
            return FileLimits.Checked(items);
        }
        catch (ArgumentException)
        {
            throw Invalid(section.Path, HostingMessages.FileTypesExpected);
        }
    }

    private static string Folder(IConfigurationSection section) =>
        Text(section) is { } path && IsFolder(path) ? path : throw Invalid(section.Path, HostingMessages.FolderExpected);

    private static bool IsFolder(string path) => Path.IsPathFullyQualified(path) && path.IndexOf('\0', StringComparison.Ordinal) < 0;

    private static SpoConfigurationException Unknown(string path) =>
        new(SpoConfigurationException.UnknownKey, path, HostingMessages.UnknownKey(path));

    private static SpoConfigurationException Invalid(string path, string expected) =>
        new(SpoConfigurationException.ValueInvalid, path, HostingMessages.ValueInvalid(path, expected));
}
