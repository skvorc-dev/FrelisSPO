using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The rules defined in code, read against the model (card P1.F14.4): a class or field the model does not have is a definition error at <see cref="SpoSecurity.Create"/>.</summary>
internal static class CodeRules
{
    internal static void CheckAgainst(RuleModel model, SecurityRealm realm)
    {
        foreach (var role in realm.CodeRoles)
        {
            foreach (var rule in role.Rules)
            {
                if (model.IdOf(rule.EntityType) is not { } id)
                    throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RuleClassUnknown(role.Name, rule.EntityType.Name));
                var view = model.ViewOf(id);
                if (rule.IsView != view is not null)
                    throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RuleViewUnknown(role.Name, rule.EntityType.Name));
                if (view is not null && !RuleModel.Grantable(view))
                    throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RuleViewUndeclared(role.Name, rule.EntityType.Name));
                if (view?.UnrestrictedReason is not null && rule.Criteria is not null)
                    throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RuleViewCriteriaUnused(role.Name, rule.EntityType.Name));
                if (rule.Criteria is { } criteria && model.ReferencePathIn(id, criteria) is { } path)
                    throw SpoSecurityException.RulePath(role.Name, rule.EntityType.Name, path);
            }
            foreach (var field in role.Fields)
                FieldOf(model, field.EntityType, field.FieldName, role.Name);
        }
        foreach (var field in realm.CodeProtectedFields)
            FieldOf(model, field.EntityType, field.FieldName, null);
    }

    /// <summary>The declaring class and number of a field the code names.</summary>
    /// <exception cref="SpoSecurityException">The class is not in the model or the field is not a persistent property of it.</exception>
    internal static (Guid EntityId, int Number) FieldOf(RuleModel model, Type type, string fieldName, string? role)
    {
        if (model.IdOf(type) is not { } entity)
            throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RuleClassUnknown(role ?? string.Empty, type.Name));
        return model.FindField(entity, fieldName)
            ?? throw SpoSecurityException.InvalidRoleDefinition(SecurityMessages.RuleFieldUnknown(type.Name, fieldName));
    }
}
