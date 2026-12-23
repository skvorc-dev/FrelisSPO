using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;

namespace PackageProviders;

internal static class ProviderSmoke
{
    internal const string Table = nameof(PackageNote);

    internal static async Task VerifyAsync(ISpoProvider provider, string? connectionString = null,
        string? prefix = null, bool verifyTranslations = false)
    {
        var builder = new SpoModelBuilder().AddModule<PackageModule>();
        if (prefix is not null)
            builder.UseTablePrefix(prefix);
        var model = builder.Build(provider);
        const string text = "O'Reilly package check";
        await using var writer = connectionString is null ? model.OpenObjectSpace() : model.OpenObjectSpace(connectionString);
        var note = writer.CreateObject<PackageNote>();
        note.Text = text;
        note.ObservedAt = DateTime.UnixEpoch;
        await writer.CommitChangesAsync();

        await using var reader = connectionString is null ? model.OpenObjectSpace() : model.OpenObjectSpace(connectionString);
        var rows = await reader.Query<PackageNote>().Where(item => item.Text == text).ToListAsync();
        if (rows.Count != 1 || rows[0].Id != note.Id)
            throw new InvalidOperationException($"{provider.Name}: the provider package did not return the saved row.");

        if (verifyTranslations)
            await VerifyTranslationsAsync(writer, note);

        Console.WriteLine($"{provider.Name} package smoke passed: one save and one parameterized query.");
    }

    private static async Task VerifyTranslationsAsync(ISpoObjectSpace writer, PackageNote note)
    {
        (string Culture, string Expected)[] translations =
        [
            ("de", "es wurde nichts geschrieben"),
            ("hr", "ništa nije zapisano"),
            ("es", "no se escribió nada"),
        ];
        var previous = CultureInfo.CurrentUICulture;
        note.ObservedAt = DateTime.SpecifyKind(DateTime.UnixEpoch, DateTimeKind.Unspecified);
        try
        {
            foreach (var (culture, expected) in translations)
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                try
                {
                    await writer.CommitChangesAsync();
                    throw new InvalidOperationException("The invalid DateTime was saved.");
                }
                catch (SpoValueException error) when (error.Code == SpoValueException.DateTimeNotUtcCode)
                {
                    if (!error.Message.Contains(expected, StringComparison.Ordinal))
                        throw new InvalidOperationException($"The installed package did not load the {culture} Core resource.", error);
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}

[SpoEntity("0193a5c2-7e41-7b3c-9f1e-2d4c8a6b1f17")]
public sealed partial class PackageNote : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public DateTime ObservedAt { get => field; set => SetPropertyValue(nameof(ObservedAt), ref field, value); }
}

public sealed class PackageModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PackageNote.SpoMetadata];
}
