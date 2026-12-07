using System.Globalization;
using Microsoft.Extensions.Configuration;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Hosting.Resources;

namespace Frelis.SPO.Hosting;

/// <summary>
/// Reads the configuration section of a data layer by hand, without the reflection binder (D-85, card P1.F9.3a): keys ignore case,
/// values are read with the invariant culture, and no value ever appears in a message.
/// </summary>
internal static class SpoConfigurationReader
{
    internal const string Mode = "Mode";
    internal const string Database = "Database";
    internal const string ConnectionString = "ConnectionString";
    internal const string ConnectionStringName = "ConnectionStringName";
    internal const string SchemaMode = "SchemaMode";
    internal const string LockWait = "LockWait";
    internal const string ExplicitLoading = "ExplicitLoading";
    internal const string AllowSystemObjectSpace = "AllowSystemObjectSpace";
    internal const string Options = "Options";
    internal const string MaxPageSize = "MaxPageSize";
    internal const string Cursor = "Cursor";
    internal const string Keys = "Keys";

    /// <summary>The one format of <c>LockWait</c>: the constant format of <see cref="TimeSpan"/>, <c>[d.]hh:mm:ss[.fffffff]</c>.</summary>
    internal const string LockWaitFormat = "c";

    private static readonly string[] Leaves = [Mode, Database, ConnectionString, ConnectionStringName, SchemaMode, LockWait, ExplicitLoading, MaxPageSize, AllowSystemObjectSpace];

    /// <summary>Fills <paramref name="options"/> from <paramref name="section"/>; <paramref name="root"/> resolves <c>ConnectionStringName</c>.</summary>
    public static void Read(IConfiguration root, IConfigurationSection section, SpoHostingOptions options)
    {
        if (Value(section, Mode) is { } mode)
        {
            if (string.Equals(mode, "Remote", StringComparison.OrdinalIgnoreCase))
                throw new SpoConfigurationException(SpoConfigurationException.RemoteNotAvailable, PathOf(section, Mode), HostingMessages.RemoteNotAvailable(PathOf(section, Mode)));
            if (!string.Equals(mode, "Direct", StringComparison.OrdinalIgnoreCase))
                throw Invalid(section, Mode, "Direct");
        }

        if (Value(section, Database) is { } database)
            options.Database = database;

        var direct = Value(section, ConnectionString);
        var name = Value(section, ConnectionStringName);
        if (direct is not null && name is not null)
            throw Twice(PathOf(section, ConnectionString), PathOf(section, ConnectionStringName));
        if (name is not null)
            direct = root.GetConnectionString(name) is { Length: > 0 } resolved
                ? resolved
                : throw new SpoConfigurationException(SpoConfigurationException.ConnectionStringNameMissing, PathOf(section, ConnectionStringName),
                    HostingMessages.ConnectionStringNameMissing(PathOf(section, ConnectionStringName)));
        if (direct is not null)
            options.ConnectionString = direct;

        if (Value(section, SchemaMode) is { } schemaMode)
            options.SchemaMode = Enum.TryParse<SpoSchemaMode>(schemaMode, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !char.IsAsciiDigit(schemaMode[0]) && schemaMode[0] != '-'
                ? parsed
                : throw Invalid(section, SchemaMode, string.Join(", ", Enum.GetNames<SpoSchemaMode>()));

        if (Value(section, LockWait) is { } lockWait)
        {
            // The constant format also reads a bare number as days ("10" is ten days): the time part is required.
            if (!lockWait.Contains(':', StringComparison.Ordinal) || !TimeSpan.TryParseExact(lockWait, LockWaitFormat, CultureInfo.InvariantCulture, out var wait))
                throw Invalid(section, LockWait, HostingMessages.LockWaitExpected);
            try
            {
                options.LockWait = wait;
            }
            catch (ArgumentException)
            {
                throw Invalid(section, LockWait, HostingMessages.LockWaitExpected);
            }
        }

        if (Value(section, ExplicitLoading) is { } explicitLoading)
            options.ExplicitLoading = bool.TryParse(explicitLoading, out var flag) ? flag : throw Invalid(section, ExplicitLoading, "true, false");

        if (Value(section, AllowSystemObjectSpace) is { } allowSystem)
            options.AllowSystemObjectSpace = bool.TryParse(allowSystem, out var allow) ? allow : throw Invalid(section, AllowSystemObjectSpace, "true, false");

        if (Value(section, MaxPageSize) is { } maxPageSize)
            options.MaxPageSize = int.TryParse(maxPageSize, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size >= 1
                ? size
                : throw Invalid(section, MaxPageSize, HostingMessages.PositiveNumberExpected);

        ReadCursor(section, options);
        ReadKeys(section, options);

        var settings = Child(section, Options);
        if (settings is not null)
        {
            if (settings.Value is { Length: > 0 })
                throw Invalid(section, Options, HostingMessages.OptionsExpected);
            foreach (var setting in settings.GetChildren())
            {
                if (setting.GetChildren().Any())
                    continue; // the walk reports it as an unknown key
                if (string.Equals(setting.Key, ConnectionString, StringComparison.OrdinalIgnoreCase) && options.ConnectionString is not null)
                    throw Twice(PathOf(section, ConnectionString), setting.Path);
                options.ProviderOptions[setting.Key] = setting.Value;
            }
        }
    }

    // Card P1.F18.10: Cursor:Keys is a list of base64 keys, the first signs. A key is a secret: no message shows it or its length.
    private static void ReadCursor(IConfigurationSection section, SpoHostingOptions options)
    {
        if (Child(section, Cursor) is not { } cursor)
            return;
        if (cursor.Value is { Length: > 0 })
            throw Invalid(section, Cursor, HostingMessages.CursorExpected);
        if (Child(cursor, Keys) is not { } list)
            return;
        var keys = new List<ReadOnlyMemory<byte>>();
        // A single value (not a list) is one key: the usual shape of an environment variable.
        var items = list.Value is { Length: > 0 } single ? [(list.Path, single)] : list.GetChildren().Where(c => !c.GetChildren().Any()).Select(c => (c.Path, c.Value)).ToArray(); // a nested key is reported as unknown by the walk
        foreach (var (path, value) in items)
        {
            if (value is null)
                throw new SpoConfigurationException(SpoConfigurationException.ValueInvalid, path, HostingMessages.ValueInvalid(path, HostingMessages.CursorKeyExpected));
            var bytes = new byte[Math.Max(value.Length, 4) / 4 * 3 + 3];
            if (!Convert.TryFromBase64String(value.Trim(), bytes, out var written))
                throw new SpoConfigurationException(SpoConfigurationException.ValueInvalid, path, HostingMessages.ValueInvalid(path, HostingMessages.CursorKeyExpected));
            keys.Add(bytes.AsMemory(0, written));
        }
        if (keys.Count == 0)
            return;
        try
        {
            options.DataLayer.UseCursorKeys(keys);
        }
        catch (ArgumentException)
        {
            throw new SpoConfigurationException(SpoConfigurationException.ValueInvalid, list.Path, HostingMessages.ValueInvalid(list.Path, HostingMessages.CursorKeyExpected));
        }
    }

    // Card P1.F16.3c: the section Keys chooses where the root keys of the tenants come from. Provider Configuration (the default) reads Root (no
    // tenant mode) and Tenants:<tenant id> (base64, 32 bytes) from the configuration itself, at every use, so a reload is followed; Provider
    // Database keeps them in the table spo_tenant_keys, wrapped by ServerKey when one is given. A key is a secret: no message shows it.
    private static void ReadKeys(IConfigurationSection section, SpoHostingOptions options)
    {
        if (Child(section, Keys) is not { } keys)
            return;
        if (keys.Value is { Length: > 0 })
            throw Invalid(section, Keys, HostingMessages.KeysExpected);
        var provider = Value(keys, "Provider") ?? "Configuration";
        if (string.Equals(provider, "Configuration", StringComparison.OrdinalIgnoreCase))
        {
            if (Value(keys, "ServerKey") is not null)
                throw Unknown(PathOf(keys, "ServerKey"));
            // The text is checked when it is used (an unreadable key is an unavailable one), and the section is read again each time.
            options.DataLayer.UseTenantKeys(SpoTenantKeys.FromConfiguration(tenant => tenant == Guid.Empty
                ? keys["Root"]
                : keys.GetSection("Tenants")[tenant.ToString("D")]));
            return;
        }
        if (!string.Equals(provider, "Database", StringComparison.OrdinalIgnoreCase))
            throw Invalid(keys, "Provider", "Configuration, Database");
        if (Value(keys, "Root") is not null)
            throw Unknown(PathOf(keys, "Root"));
        if (Child(keys, "Tenants") is { } tenants && (tenants.GetChildren().Any() || tenants.Value is not null))
            throw Unknown(tenants.Path);
        byte[]? serverKey = null;
        if (Value(keys, "ServerKey") is { } text)
        {
            Span<byte> buffer = stackalloc byte[48];
            if (text.Length > 64 || !Convert.TryFromBase64String(text, buffer, out var written) || written != 32)
                throw new SpoConfigurationException(SpoConfigurationException.ValueInvalid, PathOf(keys, "ServerKey"),
                    HostingMessages.ValueInvalid(PathOf(keys, "ServerKey"), HostingMessages.TenantKeyExpected));
            serverKey = buffer[..32].ToArray();
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
        }
        // A null array would convert to an empty memory, which is not "no server key".
        options.DataLayer.UseTenantKeys(serverKey is null ? SpoTenantKeys.StoredInDatabase() : SpoTenantKeys.StoredInDatabase(serverKey));
    }

    /// <summary>
    /// The first key of <paramref name="section"/> that is not known, as a typed error; the sections of registered layers inside it
    /// (<paramref name="layerSections"/>) are skipped, whatever their path, and so is <c>Files</c> when <paramref name="filesRead"/>.
    /// </summary>
    public static void RefuseUnknownKeys(IConfigurationSection section, IReadOnlySet<string> layerSections, bool filesRead = false)
    {
        foreach (var child in section.GetChildren())
        {
            if (layerSections.Contains(child.Path))
                continue;
            // Card P1.F5d.13: the keys of Files were read, and refused one by one, when the layer was registered from a model builder.
            if (filesRead && string.Equals(child.Key, SpoFilesConfigurationReader.Section, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Array.Exists(Leaves, leaf => string.Equals(leaf, child.Key, StringComparison.OrdinalIgnoreCase)))
            {
                if (child.GetChildren().FirstOrDefault() is { } nested)
                    throw Unknown(nested.Path);
                continue;
            }
            if (string.Equals(child.Key, Cursor, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var part in child.GetChildren())
                {
                    if (!string.Equals(part.Key, Keys, StringComparison.OrdinalIgnoreCase))
                        throw Unknown(part.Path);
                    foreach (var item in part.GetChildren())
                        if (item.GetChildren().FirstOrDefault() is { } nested)
                            throw Unknown(nested.Path);
                }
                continue;
            }
            if (string.Equals(child.Key, Keys, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var part in child.GetChildren())
                {
                    var tenants = string.Equals(part.Key, "Tenants", StringComparison.OrdinalIgnoreCase);
                    if (!tenants && !string.Equals(part.Key, "Provider", StringComparison.OrdinalIgnoreCase) && !string.Equals(part.Key, "Root", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(part.Key, "ServerKey", StringComparison.OrdinalIgnoreCase))
                        throw Unknown(part.Path);
                    foreach (var item in part.GetChildren())
                        if (!tenants || item.GetChildren().FirstOrDefault() is not null)
                            throw Unknown(item.GetChildren().FirstOrDefault()?.Path ?? item.Path);
                }
                continue;
            }
            if (!string.Equals(child.Key, Options, StringComparison.OrdinalIgnoreCase))
                throw Unknown(child.Path);
            foreach (var setting in child.GetChildren())
                if (setting.GetChildren().FirstOrDefault() is { } nested)
                    throw Unknown(nested.Path);
        }
    }

    private static IConfigurationSection? Child(IConfigurationSection section, string key) =>
        section.GetChildren().FirstOrDefault(child => string.Equals(child.Key, key, StringComparison.OrdinalIgnoreCase));

    // A value set to the empty text counts as not set.
    private static string? Value(IConfigurationSection section, string key) =>
        Child(section, key)?.Value is { Length: > 0 } value ? value.Trim() : null;

    private static string PathOf(IConfigurationSection section, string key) => Child(section, key)?.Path ?? ConfigurationPath.Combine(section.Path, key);

    private static SpoConfigurationException Unknown(string path) =>
        new(SpoConfigurationException.UnknownKey, path, HostingMessages.UnknownKey(path));

    private static SpoConfigurationException Invalid(IConfigurationSection section, string key, string expected) =>
        new(SpoConfigurationException.ValueInvalid, PathOf(section, key), HostingMessages.ValueInvalid(PathOf(section, key), expected));

    internal static SpoConfigurationException Twice(string first, string second) =>
        new(SpoConfigurationException.ConnectionStringTwice, second, HostingMessages.ConnectionStringTwice(first, second));
}
