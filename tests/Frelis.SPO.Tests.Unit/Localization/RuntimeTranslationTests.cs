using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Localization;
using Frelis.SPO.Abstractions.Resources;
using Frelis.SPO.Core.Data;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Localization;

public sealed class RuntimeTranslationTests
{
    private const string TextContainsNul = "CoreMessages.TextContainsNul";
    private const string LockTimeout = "AbstractionsMessages.LockTimeout";
    private const string KeyTextInvalid = "AbstractionsMessages.KeyTextInvalid";

    [Fact]
    public void AddsFrenchAndUsesItForARegionalCulture()
    {
        SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("fr"), new Dictionary<string, string>
        {
            [TextContainsNul] = "La colonne '{1}' de la table '{0}' contient un caractère NUL.",
        });

        InCulture("fr-CA", () =>
        {
            var failure = SpoValueException.TextContainsNul("Customers", "Name");
            Assert.Equal("SPO1026", failure.Code);
            Assert.Contains("La colonne 'Name' de la table 'Customers' contient un caractère NUL.", failure.Message);
            Assert.Contains("A lock held by another transaction", new SpoLockTimeoutException().Message);
        });
    }

    [Fact]
    public void AOneStringGermanOverrideKeepsOtherGermanMessages()
    {
        SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("de"), new Dictionary<string, string>
        {
            [LockTimeout] = "Die Sperre für diesen Vorgang wurde nicht rechtzeitig freigegeben.",
        });

        InCulture("de-DE", () =>
        {
            var failure = new SpoLockTimeoutException();
            Assert.Equal("SPO1113", failure.Code);
            Assert.Contains("Die Sperre für diesen Vorgang", failure.Message);
            Assert.Contains("NUL-Zeichen", SpoValueException.TextContainsNul("Customers", "Name").Message);
        });
    }

    [Fact]
    public void AnUnregisteredCultureStillUsesNeutralEnglish()
    {
        SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("en-GB"), new Dictionary<string, string>
        {
            [LockTimeout] = "The British English override.",
        });

        InCulture("is-IS", () => Assert.Contains("A lock held by another transaction", new SpoLockTimeoutException().Message));
    }

    [Fact]
    public void RegistrationCopiesAndMergesEntriesWithMoreSpecificCulturesFirst()
    {
        var entries = new Dictionary<string, string> { [LockTimeout] = "A espera pela transação expirou." };
        SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("pt"), entries);
        entries[LockTimeout] = "Mutation on the caller's dictionary";
        SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("pt"), new Dictionary<string, string>
        {
            [TextContainsNul] = "A tabela '{0}', coluna '{1}', contém NUL.",
        });
        SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("pt-BR"), new Dictionary<string, string>
        {
            [TextContainsNul] = "NUL na coluna '{1}' da tabela '{0}'.",
        });

        InCulture("pt-BR", () =>
        {
            Assert.Contains("A espera pela transação expirou.", new SpoLockTimeoutException().Message);
            Assert.Contains("NUL na coluna 'Name' da tabela 'Customers'.", SpoValueException.TextContainsNul("Customers", "Name").Message);
        });
        InCulture("pt-PT", () => Assert.Contains("A tabela 'Customers', coluna 'Name', contém NUL.",
            SpoValueException.TextContainsNul("Customers", "Name").Message));
    }

    [Theory]
    [InlineData("{0} {2}")]
    [InlineData("{0} {0} {1}")]
    [InlineData("{0}")]
    [InlineData("{0} {1,8}")]
    [InlineData("{0} {1:raw}")]
    [InlineData("{0 {1}")]
    [InlineData("{{0}} {1}")]
    [InlineData(" ")]
    public void RefusesTranslationsThatChangeFormatItems(string invalid) =>
        Assert.Throws<ArgumentException>("translations", () => SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("nl"),
            new Dictionary<string, string> { [TextContainsNul] = invalid }));

    [Fact]
    public void RejectsTheWholeRegistrationWhenAKeyIsUnknown()
    {
        const string unknown = "UnknownGroup.private-input-canary";
        var error = Assert.Throws<ArgumentException>("translations", () => SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("da"),
            new Dictionary<string, string>
            {
                [LockTimeout] = "A translation that must not be published.",
                [unknown] = "Unknown text.",
            }));

        Assert.DoesNotContain(unknown, error.Message);
        InCulture("da", () => Assert.Contains("A lock held by another transaction", new SpoLockTimeoutException().Message));
    }

    [Theory]
    [InlineData("Clé non valide.")]
    [InlineData("Clé non valide (SPO1504).")]
    [InlineData("Clé non valide (SPO1505, SPO1504).")]
    public void RequiresLiteralErrorCodesToStayTheSame(string text) =>
        Assert.Throws<ArgumentException>("translations", () => SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("fr-CH"),
            new Dictionary<string, string> { [KeyTextInvalid] = text }));

    [Fact]
    public void ATranslationCanKeepALiteralErrorCode()
    {
        SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("it"), new Dictionary<string, string>
        {
            [KeyTextInvalid] = "Il testo della chiave non è valido (SPO1505).",
        });

        InCulture("it-IT", () => Assert.Equal("Il testo della chiave non è valido (SPO1505).", AbstractionsMessages.KeyTextInvalid));
    }

    [Theory]
    [InlineData("CoreMessages.SPO1226_Description")]
    [InlineData("CoreMessages.SPO1350_Description")]
    public void RefusesTranslationsForCatalogOnlyErrorDescriptions(string key) =>
        Assert.Throws<ArgumentException>("translations", () => SpoLocalization.RegisterCulture(CultureInfo.GetCultureInfo("nl"),
            new Dictionary<string, string> { [key] = "Application description." }));

    [Theory]
    [InlineData("en", "a soft-deleted row keeps its reference")]
    [InlineData("de", "eine per Soft Delete gelöschte Zeile behält ihre Referenz")]
    [InlineData("es", "una fila con borrado lógico conserva su referencia")]
    [InlineData("hr", "meko obrisani redak zadržava svoju referencu")]
    public void ReferringObjectMessageExplainsWhyRemovingSavedReferrersNeedsPurge(string culture, string explanation) =>
        InCulture(culture, () => Assert.Contains(explanation,
            Frelis.SPO.Core.Resources.CoreMessages.ObjectSpaceReferencedNewObject("Target", "Owner"), StringComparison.Ordinal));

    private static void InCulture(string name, Action action)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
