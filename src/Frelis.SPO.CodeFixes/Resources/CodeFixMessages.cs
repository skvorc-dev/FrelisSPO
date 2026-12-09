using System.Globalization;
using System.Resources;

namespace Frelis.SPO.CodeFixes.Resources;

internal static class CodeFixMessages
{
    private static readonly ResourceManager Messages = new("Frelis.SPO.CodeFixes.Resources.CodeFixMessages", typeof(CodeFixMessages).Assembly);

    public static string Get(string name) => Messages.GetString(name, CultureInfo.CurrentUICulture)
        ?? throw new InvalidOperationException($"Missing code-fix message {name}.");
}
