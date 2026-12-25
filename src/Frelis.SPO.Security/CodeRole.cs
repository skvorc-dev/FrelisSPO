using System.Security.Cryptography;
using System.Text;

namespace Frelis.SPO.Security;

/// <summary>An access rule defined in code: a class or view, what it grants and the criteria in their stored JSON form, or null for every row.</summary>
internal sealed record CodeAccessRule(Type EntityType, SpoOperations Operations, string? Criteria, bool IsView = false);

/// <summary>A member grant defined in code: read or write on one field of a class.</summary>
internal sealed record CodeFieldGrant(Type EntityType, string FieldName, SpoOperations Access);

/// <summary>A field the code protects: a type grant alone does not cover it.</summary>
internal sealed record CodeProtectedField(Type EntityType, string FieldName);

/// <summary>A role defined in code, checked and with the hash that tells the seeder whether the tenant's copy is current (cards P1.F14.3, P1.F14.4).</summary>
internal sealed record CodeRole(string Name, bool IsAdministrative, IReadOnlyList<string> Implied, IReadOnlyList<CodeAccessRule> Rules,
    IReadOnlyList<CodeFieldGrant> Fields, IReadOnlyList<string> Operations)
{
    /// <summary>The hash of the definition: SHA-256 over the name, the administrative flag, the sorted implied names and the sorted rules, in lower-case hex (64 characters).</summary>
    /// <remarks>The rules join the hash by class name, never by entity id, so the hash does not depend on the model; a changed rule replaces the stored role's rules at the next seeding.</remarks>
    internal string Hash { get; } = Compute(Name, IsAdministrative, Implied, Rules, Fields, Operations);

    private static string Compute(string name, bool administrative, IReadOnlyList<string> implied, IReadOnlyList<CodeAccessRule> rules,
        IReadOnlyList<CodeFieldGrant> fields, IReadOnlyList<string> operations)
    {
        var text = new StringBuilder();
        text.Append(name.Length).Append(':').Append(name).Append(administrative ? "|A" : "|-");
        foreach (var other in implied.Order(StringComparer.Ordinal))
            text.Append("|>").Append(other.Length).Append(':').Append(other);
        foreach (var rule in rules.Select(r => $"{r.EntityType.FullName}#{(int)r.Operations}#{r.Criteria}").Order(StringComparer.Ordinal))
            text.Append("|R").Append(rule.Length).Append(':').Append(rule);
        foreach (var field in fields.Select(f => $"{f.EntityType.FullName}#{f.FieldName}#{(int)f.Access}").Order(StringComparer.Ordinal))
            text.Append("|F").Append(field.Length).Append(':').Append(field);
        foreach (var operation in operations.Order(StringComparer.Ordinal))
            text.Append("|O").Append(operation.Length).Append(':').Append(operation);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
