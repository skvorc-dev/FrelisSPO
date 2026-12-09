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
    public void TheIdeCanComposeBothProviders()
    {
        using var host = new ContainerConfiguration().WithAssembly(typeof(NewEntityIdCodeFix).Assembly).CreateContainer();
        Assert.Collection(host.GetExports<CodeFixProvider>().OrderBy(provider => provider.GetType().Name, StringComparer.Ordinal),
            provider => Assert.IsType<NewEntityIdCodeFix>(provider), provider => Assert.IsType<UntrackedSetterCodeFix>(provider));
    }

    [Theory]
    [InlineData("en", "Assign a new entity ID", "Use SetPropertyValue in this setter")]
    [InlineData("de", "Neue Entitäts-ID zuweisen", "SetPropertyValue in diesem Setter verwenden")]
    [InlineData("hr", "Dodijeli novi ID entiteta", "Upotrijebi SetPropertyValue u ovom setteru")]
    [InlineData("es", "Asignar un nuevo ID de entidad", "Usar SetPropertyValue en este setter")]
    public void TitlesUseTheIdeLanguage(string language, string entityTitle, string setterTitle)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(entityTitle, CodeFixMessages.Get("NewEntityId"));
            Assert.Equal(setterTitle, CodeFixMessages.Get("TrackSetter"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
