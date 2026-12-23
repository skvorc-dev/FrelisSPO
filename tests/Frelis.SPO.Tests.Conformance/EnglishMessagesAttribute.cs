using System.Globalization;
using System.Reflection;
using Xunit.Sdk;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// For a test that reads the English text of a message: messages follow <see cref="CultureInfo.CurrentUICulture"/>, so the test sets
/// it itself instead of assuming the machine's language. The culture of values (<see cref="CultureInfo.CurrentCulture"/>) stays.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class EnglishMessagesAttribute : BeforeAfterTestAttribute
{
    private CultureInfo? previous;

    public override void Before(MethodInfo methodUnderTest)
    {
        previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }

    public override void After(MethodInfo methodUnderTest) => CultureInfo.CurrentUICulture = previous!;
}
