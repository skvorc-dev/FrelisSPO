using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Frelis.SPO.Generators;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed partial class AnalyzerMessageResourcesTests
{
    [Fact]
    public void EveryShippedLocaleKeepsTheSameDiagnosticFormatArguments()
    {
        var descriptors = typeof(Diagnostics).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(static field => field.GetValue(null)).OfType<DiagnosticDescriptor>().ToArray();
        Assert.NotEmpty(descriptors);
        foreach (var descriptor in descriptors)
        {
            var english = descriptor.MessageFormat.ToString(CultureInfo.InvariantCulture);
            foreach (var language in new[] { "de", "es", "hr" })
            {
                var translated = descriptor.MessageFormat.ToString(CultureInfo.GetCultureInfo(language));
                Assert.True(Arguments(english).SequenceEqual(Arguments(translated)), $"{descriptor.Id} ({language})");
                Assert.Equal(CompositeFormat.Parse(english).MinimumArgumentCount, CompositeFormat.Parse(translated).MinimumArgumentCount);
            }
        }
    }

    private static IEnumerable<string> Arguments(string message) => Placeholder().Matches(message)
        .Select(static match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    [GeneratedRegex(@"(?<!\{)\{([0-9]+)(?=[},:])", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
