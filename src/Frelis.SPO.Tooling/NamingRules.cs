using System.Globalization;
using System.Text;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Tooling;

internal static class NamingRules
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
        "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
        "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
        "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
        "file", "global", "nint", "nuint", "record", "required", "scoped", "var",
    };

    internal static bool IsCSharpName(string name) => IsSqlName(name) && !Keywords.Contains(name);

    internal static bool IsSqlName(string name)
    {
        try
        {
            _ = new SqlIdentifier(name);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static string Member(string text, string fallback)
    {
        var name = new StringBuilder(text.Length);
        var capitalize = true;
        foreach (var character in text)
        {
            if (!char.IsAsciiLetterOrDigit(character))
            {
                capitalize = true;
                continue;
            }

            name.Append(capitalize ? char.ToUpperInvariant(character) : character);
            capitalize = false;
        }
        if (name.Length == 0)
            return fallback;
        if (char.IsAsciiDigit(name[0]))
            name.Insert(0, fallback);
        return name.ToString();
    }

    internal static string Unique(string name, HashSet<string> names)
    {
        var candidate = name;
        for (var suffix = 2; !names.Add(candidate); suffix++)
            candidate = name + suffix.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    internal static HashSet<string> FileNames(string moduleName) => new(StringComparer.OrdinalIgnoreCase)
    {
        moduleName, "Con", "Prn", "Aux", "Nul", "Com1", "Com2", "Com3", "Com4", "Com5", "Com6", "Com7",
        "Com8", "Com9", "Lpt1", "Lpt2", "Lpt3", "Lpt4", "Lpt5", "Lpt6", "Lpt7", "Lpt8", "Lpt9",
        // The generated attributes are written unqualified, so no entity may take the name of one (or of its Attribute class).
        "SpoEntity", "SpoField", "SpoColumn", "SpoAssociation", "SpoMaxLength", "SpoPrecision", "SpoIndex", "SpoBaseObject",
        "SpoDatabaseKey", "SpoSoftDelete", "SpoVersioning", "SpoLegacyColumns",
        "SpoEntityAttribute", "SpoFieldAttribute", "SpoColumnAttribute", "SpoAssociationAttribute", "SpoMaxLengthAttribute",
        "SpoPrecisionAttribute", "SpoIndexAttribute", "SpoBaseObjectAttribute", "SpoDatabaseKeyAttribute", "SpoSoftDeleteAttribute",
        "SpoVersioningAttribute", "SpoLegacyColumnsAttribute", "SpoMetadata",
    };
}
