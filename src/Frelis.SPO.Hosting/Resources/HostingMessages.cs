using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.Hosting.Resources;

/// <summary>Reads Hosting's user-visible messages from the embedded <c>HostingMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages name configuration keys, never their values. An unsupported culture falls back to English.</remarks>
internal static class HostingMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Hosting.Resources.HostingMessages", typeof(HostingMessages).Assembly);

    internal static string UnknownKey(string key) => Format(nameof(UnknownKey), key);

    internal static string RemoteNotAvailable(string key) => Format(nameof(RemoteNotAvailable), key);

    internal static string ValueInvalid(string key, string expected) => Format(nameof(ValueInvalid), key, expected);

    internal static string ConnectionStringTwice(string first, string second) => Format(nameof(ConnectionStringTwice), first, second);

    internal static string ConnectionStringNameMissing(string key) => Format(nameof(ConnectionStringNameMissing), key);

    internal static string DatabaseMissing(string key) => Format(nameof(DatabaseMissing), key);

    internal static string DatabaseNotRegistered(string key, string known) => Format(nameof(DatabaseNotRegistered), key, known);

    internal static string ProviderTwice(string layer) => Format(nameof(ProviderTwice), layer);

    internal static string ResolverWithDatabase(string layer) => Format(nameof(ResolverWithDatabase), layer);

    internal static string LockWaitExpected => Get(nameof(LockWaitExpected));

    internal static string OptionsExpected => Get(nameof(OptionsExpected));

    internal static string PositiveNumberExpected => Get(nameof(PositiveNumberExpected));

    internal static string SectionExpected => Get(nameof(SectionExpected));

    internal static string FileSizeExpected => Get(nameof(FileSizeExpected));

    internal static string FileTypesExpected => Get(nameof(FileTypesExpected));

    internal static string FolderExpected => Get(nameof(FolderExpected));

    internal static string CursorExpected => Get(nameof(CursorExpected));

    internal static string CursorKeyExpected => Get(nameof(CursorKeyExpected));

    internal static string KeysExpected => Get(nameof(KeysExpected));

    internal static string TenantKeyExpected => Get(nameof(TenantKeyExpected));

    private static string Format(string name, params object[] args) => string.Format(CultureInfo.CurrentUICulture, Get(name), args);

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(HostingMessages), name)
        ?? throw new InvalidOperationException($"Missing Hosting resource '{name}'.");
}
