using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Resources;

/// <summary>Reads Abstractions' user-visible messages from the embedded <c>AbstractionsMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages never contain SQL text or values. An unsupported culture falls back to English.</remarks>
internal static class AbstractionsMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Abstractions.Resources.AbstractionsMessages", typeof(AbstractionsMessages).Assembly);

    internal static string CapabilityMissing(string providerName, SpoCapability capability) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(CapabilityMissing)), providerName, capability);

    internal static string CapabilityMissingFor(string providerName, SpoCapability capability, string requiredBy) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(CapabilityMissingFor)), providerName, capability, requiredBy);

    internal static string CiphertextInvalid(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(CiphertextInvalid)), entity, property);

    internal static string TenantKeyUnavailable(Guid tenantId) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TenantKeyUnavailable)), tenantId);

    internal static string TenantKeyMismatch(Guid tenantId) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TenantKeyMismatch)), tenantId);

    internal static string ContentErased(Guid fileId) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ContentErased)), fileId);

    internal static string KeyUnknown(Guid keyId) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyUnknown)), keyId);

    internal static string SqlFormatNotAllowed => Get(nameof(SqlFormatNotAllowed));

    internal static string SqlIdentifierInvalid => Get(nameof(SqlIdentifierInvalid));

    internal static string SqlParameterNameInvalid => Get(nameof(SqlParameterNameInvalid));

    internal static string EntityIdEmpty => Get(nameof(EntityIdEmpty));

    internal static string KeyTextInvalid => Get(nameof(KeyTextInvalid));
    internal static string ViewKeyTextInvalid => Get(nameof(ViewKeyTextInvalid));

    internal static string KeyValueInvalid => Get(nameof(KeyValueInvalid));

    internal static string LockWaitUnbounded => Get(nameof(LockWaitUnbounded));

    internal static string LockTimeout => Get(nameof(LockTimeout));

    internal static string Deadlock => Get(nameof(Deadlock));

    internal static string SerializationFailure => Get(nameof(SerializationFailure));

    internal static string LockConflict => Get(nameof(LockConflict));

    internal static string RetriesNegative => Get(nameof(RetriesNegative));

    internal static string SchemaMismatch(SpoSchemaMismatchKind kind, string table, string? column) =>
        string.Format(CultureInfo.CurrentUICulture, Get("Schema" + kind), table, column);

    internal static string FileWithoutObjectSpace => Get(nameof(FileWithoutObjectSpace));

    internal static string SoftDeletedRows(string table, string column, long count) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(SoftDeletedRows)), table, column, count);

    // A few differences are named, the rest are counted (CHK-01).
    private const int NamedDifferences = 3;

    internal static string SchemaMismatch(IReadOnlyList<SpoSchemaDifference> differences)
    {
        if (differences.Count == 1)
        {
            var only = differences[0];
            if (only.ExpectedCollation is not null)
                return IndexKeyCollationMismatch(only);
            return only.ActualType is not null ? UnsupportedColumnType(only) : SchemaMismatch(only.Kind, only.Table, only.Index ?? only.Column);
        }
        var named = differences.Take(NamedDifferences).Select(d => d.ExpectedCollation is not null ? IndexKeyCollationMismatch(d)
            : d.ActualType is not null ? UnsupportedColumnType(d)
            : d.Kind == SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns ? SchemaMismatch(d.Kind, d.Table, null)
            : (d.Index ?? d.Column) is { } part ? $"{d.Kind} {d.Table}.{part}" : $"{d.Kind} {d.Table}").ToList();
        if (differences.Count > NamedDifferences)
        {
            var remaining = differences.Count - NamedDifferences;
            var link = differences.FirstOrDefault(d => d.Kind == SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns);
            if (link.Kind == SpoSchemaMismatchKind.GeneratedLinkTableHasExtraColumns && !differences.Take(NamedDifferences).Contains(link))
            {
                named.Add(SchemaMismatch(link.Kind, link.Table, null));
                remaining--;
            }
            if (remaining > 0)
                named.Add(string.Format(CultureInfo.CurrentUICulture, Get("SchemaMismatchMore"), remaining));
        }
        return string.Format(CultureInfo.CurrentUICulture, Get("SchemaMismatchMany"), differences.Count, string.Join("; ", named));
    }

    private static string IndexKeyCollationMismatch(SpoSchemaDifference difference) =>
        string.Format(CultureInfo.CurrentUICulture, Get("SchemaIndexKeyCollation"), difference.Table, difference.Index, difference.Column,
            difference.ExpectedCollation, difference.ActualCollation ?? "—");

    private static string UnsupportedColumnType(SpoSchemaDifference difference) =>
        string.Format(CultureInfo.CurrentUICulture, Get("SchemaUnsupportedColumnType"), difference.Table, difference.Column,
            difference.ActualType, difference.AcceptedTypes);

    internal static string MigrationBelowOldestSupported(string stream, long version, long oldestSupported) =>
        string.Format(CultureInfo.CurrentUICulture, Get("MigrationStateBelowOldest"), stream, version, oldestSupported);

    internal static string MigrationState(SpoMigrationStateKind kind, string? name, long? version) => kind switch
    {
        SpoMigrationStateKind.BelowOldestSupported => throw new ArgumentException("Use the stream and version overload for a squash point.", nameof(kind)),
        SpoMigrationStateKind.NotUnderMigrations => string.Format(CultureInfo.CurrentUICulture, Get("MigrationStateNotUnderMigrations"), name),
        SpoMigrationStateKind.Newer => string.Format(CultureInfo.CurrentUICulture, Get("MigrationStateNewer"), name, version),
        SpoMigrationStateKind.ChecksumMismatch => string.Format(CultureInfo.CurrentUICulture, Get("MigrationStateChecksumMismatch"), name, version),
        _ => name is null
            ? Get("MigrationStatePendingEmpty")
            : string.Format(CultureInfo.CurrentUICulture, Get("MigrationStatePending"), name),
    };

    internal static string MigrationFeatureOff(Schema.SpoGuardedFeature feature, string stream) =>
        string.Format(CultureInfo.CurrentUICulture, Get("MigrationFeatureOff" + feature), stream);

    // For EngineTooOld the operation slot carries the engine's version and the table slot the version needed; otherwise they are operation and table.
    internal static string MigrationOperation(SpoMigrationOperationFailureKind kind, string provider, string? operation, string? table, string? column) =>
        string.Format(CultureInfo.CurrentUICulture, Get("MigrationOperation" + kind), provider, operation, table, column);

    internal static string MigrationRun(SpoMigrationRunKind kind, string stream, long version, string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get("MigrationRun" + kind), stream, version, name);

    internal static string MigrationScriptUnavailable(string steps) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(MigrationScriptUnavailable)), steps);

    internal static string UpdateError(Updates.SpoUpdateErrorKind kind, string module, string id, string phase) =>
        string.Format(CultureInfo.CurrentUICulture, Get("UpdateError" + kind), module, id, phase);

    internal static string MigrationAdoption(SpoMigrationAdoptionKind kind, string stream, string? foreignVersion, string? source, string? detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get("MigrationAdoption" + kind), stream, foreignVersion ?? "(none)", null, source, detail);

    internal static string ApplicationConnection(SpoApplicationConnectionKind kind, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get("ApplicationConnection" + kind), provider);

    internal static string ExecutionContext(SpoExecutionContextKind kind) => Get("ExecutionContext" + kind);

    internal static string ExecutionContextEmptyId(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ExecutionContextEmptyId)), member);

    internal static string ConstraintViolation => Get(nameof(ConstraintViolation));

    internal static string UniqueViolation => Get(nameof(UniqueViolation));

    internal static string ForeignKeyViolation => Get(nameof(ForeignKeyViolation));

    internal static string NotNullViolation => Get(nameof(NotNullViolation));

    internal static string CheckViolation => Get(nameof(CheckViolation));

    internal static string TransientError => Get(nameof(TransientError));

    internal static string NavigationNotLoaded(string entity, string navigation) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(NavigationNotLoaded)), entity, navigation);

    internal static string NavigationNotLoadedSpaceGone(string entity, string navigation) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(NavigationNotLoadedSpaceGone)), entity, navigation);

    internal static string DelayedNotLoadedMessage(string entity, string property, bool objectSpaceGone) =>
        objectSpaceGone ? DelayedNotLoadedSpaceGone(entity, property) : DelayedNotLoaded(entity, property);

    internal static string DelayedOriginalNotLoaded(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DelayedOriginalNotLoaded)), entity, property);

    internal static string DelayedNotLoaded(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DelayedNotLoaded)), entity, property);

    internal static string DelayedNotLoadedSpaceGone(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DelayedNotLoadedSpaceGone)), entity, property);

    internal static string PropertyNotPersistent(string entity, string propertyName) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(PropertyNotPersistent)), entity, propertyName);

    internal static string CollectionNotHandWritten(string entity, string propertyName, string elementType) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(CollectionNotHandWritten)), entity, propertyName, elementType);

    internal static string ReferenceValueInvalid(string entity, string propertyName, string keyType) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ReferenceValueInvalid)), entity, propertyName, keyType);

    // One resource per SpoObjectStateException code, named after it.
    internal static string ObjectState(string code, string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get("ObjectState" + code), entity);

    internal static string AccessDenied(string entity, string operation, string reasonCode) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(AccessDenied)), entity, operation, reasonCode);

    internal static string ReadDenied(string entity, string reasonCode) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ReadDenied)), entity, reasonCode);

    internal static string ChangeEntryExpired => Get(nameof(ChangeEntryExpired));

    internal static string FieldNotGranted(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FieldNotGranted)), entity, property);

    internal static string FilterContextMarker => Get(nameof(FilterContextMarker));

    internal static string FilterEntityMismatch => Get(nameof(FilterEntityMismatch));

    internal static string FilterOtherEntity(string filterEntity, string queried) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FilterOtherEntity)), filterEntity, queried);

    internal static string FilterStoredVersion(int version, int supported) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FilterStoredVersion)), version, supported);

    // A stored filter is the application's data, so the field may be named (card P1.F18.5b); input from outside never gets here.
    internal static string FilterStoredField(string field, string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FilterStoredField)), field, entity);

    // The reason is a word of the resources, the kind an enum name: neither carries any of the input (D-32).
    internal static string FilterSyntax(int position, Query.SpoFilterTokenKind tokenKind, Query.SpoFilterSyntaxError reason) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FilterSyntax)), position, tokenKind, Get(nameof(FilterSyntax) + reason));

    internal static string SubjectErased(string entity, string field, string subjectEntity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(SubjectErased)), entity, field, subjectEntity);

    internal static string SubjectRestricted(string entity, string operation, string subjectEntity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(SubjectRestricted)), entity, operation, subjectEntity);

    internal static string LocalizationNamedCultureRequired => Get(nameof(LocalizationNamedCultureRequired));

    internal static string LocalizationUnknownKey => Get(nameof(LocalizationUnknownKey));

    internal static string LocalizationInvalidFormat(string key) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(LocalizationInvalidFormat)), key);

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(AbstractionsMessages), name)
        ?? throw new InvalidOperationException($"Missing Abstractions resource '{name}'.");
}
