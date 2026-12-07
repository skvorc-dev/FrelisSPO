using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// A file property whose file's content is encrypted (D-93, card P1.F5d.11): the reference, its declaration and the path from the owning class to the
/// data subject of personal data.
/// </summary>
/// <remarks>Built when the model is built, since the path needs every class. The reference's own key column is never encrypted.</remarks>
/// <param name="Association">The reference to the file.</param>
/// <param name="Protection">What <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> on the property declares.</param>
/// <param name="SubjectPath">The field numbers of the references from the owning class to its data subject; empty when the owner is the subject; null for confidential content.</param>
internal sealed record ProtectedFileProperty(AssociationMetadata Association, ProtectionMetadata Protection, IReadOnlyList<int>? SubjectPath);
