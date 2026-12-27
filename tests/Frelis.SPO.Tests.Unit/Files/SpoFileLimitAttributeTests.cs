using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Files;

public sealed class SpoFileLimitAttributeTests
{
    [Fact]
    public void AllowedTypesAreAReadOnlySnapshotOfTheConstructorArguments()
    {
        var types = new[] { "image/*", "application/pdf" };
        var limit = new SpoFileLimitAttribute("20MB", types);
        types[0] = "text/plain";

        Assert.Equal(["image/*", "application/pdf"], limit.AllowedTypes);
        var view = Assert.IsAssignableFrom<IList<string>>(limit.AllowedTypes);
        Assert.Throws<NotSupportedException>(() => view[0] = "text/plain");
        Assert.Empty(new SpoFileLimitAttribute().AllowedTypes);
    }
}
