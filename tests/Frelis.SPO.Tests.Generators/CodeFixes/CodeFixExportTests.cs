using System.Composition.Hosting;
using System.Globalization;
using Frelis.SPO.CodeFixes;
using Frelis.SPO.CodeFixes.Resources;
using Microsoft.CodeAnalysis.CodeFixes;
using Xunit;

namespace Frelis.SPO.Tests.Generators.CodeFixes;

public sealed class CodeFixExportTests
{
    [Fact]
    public void TheIdeCanComposeTheProviders()
    {
        using var host = new ContainerConfiguration().WithAssembly(typeof(NewEntityIdCodeFix).Assembly).CreateContainer();
        Assert.Collection(host.GetExports<CodeFixProvider>().OrderBy(provider => provider.GetType().Name, StringComparer.Ordinal),
            provider => Assert.IsType<NewEntityIdCodeFix>(provider), provider => Assert.IsType<NextFieldNumberCodeFix>(provider),
            provider => Assert.IsType<SynchronizeRegistryCodeFix>(provider), provider => Assert.IsType<UntrackedSetterCodeFix>(provider));
    }

    [Theory]
    [InlineData("en", "Assign a new entity ID", "Use SetPropertyValue in this setter", "Assign the next free field number", "Synchronize registry")]
    [InlineData("de", "Neue Entitäts-ID zuweisen", "SetPropertyValue in diesem Setter verwenden", "Nächste freie Feldnummer zuweisen", "Registrierung synchronisieren")]
    [InlineData("hr", "Dodijeli novi ID entiteta", "Upotrijebi SetPropertyValue u ovom setteru", "Dodijeli sljedeći slobodan broj polja", "Sinkroniziraj registar")]
    [InlineData("es", "Asignar un nuevo ID de entidad", "Usar SetPropertyValue en este setter", "Asignar el siguiente número de campo libre", "Sincronizar el registro")]
    public void TitlesUseTheIdeLanguage(string language, string entityTitle, string setterTitle, string fieldTitle, string syncTitle)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(entityTitle, CodeFixMessages.Get("NewEntityId"));
            Assert.Equal(setterTitle, CodeFixMessages.Get("TrackSetter"));
            Assert.Equal(fieldTitle, CodeFixMessages.Get("NextFieldNumber"));
            Assert.Equal(syncTitle, CodeFixMessages.Get("SynchronizeRegistry"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
