using Microsoft.CodeAnalysis;
using Frelis.SPO.Generators.Resources;

namespace Frelis.SPO.Generators;

internal static class Diagnostics
{
    private const string Category = "Frelis.SPO";

    public static readonly DiagnosticDescriptor NotPartial = Error("SPO0001");

    public static readonly DiagnosticDescriptor InvalidEntityId = Error("SPO0002");

    public static readonly DiagnosticDescriptor DuplicateEntityId = Error("SPO0003");

    public static readonly DiagnosticDescriptor InvalidFieldNumber = Error("SPO0004");

    public static readonly DiagnosticDescriptor UnsupportedType = Error("SPO0005");

    public static readonly DiagnosticDescriptor MissingAccessor = Error("SPO0006");

    public static readonly DiagnosticDescriptor GenericEntity = Error("SPO0007");

    public static readonly DiagnosticDescriptor UnsupportedEntityKind = Error("SPO0008");

    public static readonly DiagnosticDescriptor UnsupportedEnumUnderlyingType = Error("SPO0009");

    public static readonly DiagnosticDescriptor UnsupportedBaseClass = Error("SPO0010");

    public static readonly DiagnosticDescriptor ReservedFieldNumber = Error("SPO0011");

    public static readonly DiagnosticDescriptor AbstractEntity = Warning("SPO0012");

    public static readonly DiagnosticDescriptor HidesBaseMember = Error("SPO0013");

    public static readonly DiagnosticDescriptor ModuleNameMustEndInModule = Error("SPO0014");

    public static readonly DiagnosticDescriptor KeyNotGuid = Error("SPO0017");

    // SPO0026–SPO0028, SPO0030, SPO0031 and SPO0033 belonged to the association attributes that [SpoAssociation] replaced; retired (D-83, D-109).
    public static readonly DiagnosticDescriptor NavigationNotPartial = Error("SPO0025");

    public static readonly DiagnosticDescriptor AssociationTargetNotEntity = Error("SPO0029");

    public static readonly DiagnosticDescriptor InvalidNavigation = Error("SPO0032");

    public static readonly DiagnosticDescriptor PrecisionNotDecimal = Error("SPO0034");

    public static readonly DiagnosticDescriptor PrecisionOutOfRange = Error("SPO0035");

    public static readonly DiagnosticDescriptor InvalidMigrationClass = Error("SPO0036");

    public static readonly DiagnosticDescriptor InvalidMigrationAttribute = Error("SPO0037");

    public static readonly DiagnosticDescriptor DuplicateMigrationVersion = Error("SPO0038");

    public static readonly DiagnosticDescriptor EnumFormatInvalid = Error("SPO0039");

    public static readonly DiagnosticDescriptor SettingOnLiteObject = Error("SPO0041");

    public static readonly DiagnosticDescriptor SetterDoesNotTrackChange = Error("SPO0042");

    public static readonly DiagnosticDescriptor EntityIdUsedByReference = Error("SPO0043");

    public static readonly DiagnosticDescriptor AsyncOnlyHook = Warning("SPO0044");

    public static readonly DiagnosticDescriptor EntityIdSharedByReferences = Warning("SPO0045");

    public static readonly DiagnosticDescriptor DefaultPropertyNotPersistent = Error("SPO0046");

    public static readonly DiagnosticDescriptor EntityCreatedWithNew = Warning("SPO0047");

    public static readonly DiagnosticDescriptor CollectionWithoutReference = Error("SPO0048");

    public static readonly DiagnosticDescriptor DuplicateAssociationName = Error("SPO0049");

    public static readonly DiagnosticDescriptor InvalidKeyProperty = Error("SPO0050");

    public static readonly DiagnosticDescriptor UniqueOnCollection = Error("SPO0051");

    public static readonly DiagnosticDescriptor ReferenceWithoutField = Error("SPO0052");

    public static readonly DiagnosticDescriptor ReferenceTargetKeyUnknown = Error("SPO0053");

    public static readonly DiagnosticDescriptor HookLockMisplaced = Error("SPO0054");

    public static readonly DiagnosticDescriptor IndexPropertyNotPersistent = Error("SPO0055");

    public static readonly DiagnosticDescriptor IndexPropertyTwice = Error("SPO0056");

    public static readonly DiagnosticDescriptor IndexNameTwice = Error("SPO0057");

    public static readonly DiagnosticDescriptor IndexWithoutProperties = Error("SPO0058");

    public static readonly DiagnosticDescriptor IndexNotDeletedWithoutSoftDelete = Error("SPO0059");

    public static readonly DiagnosticDescriptor MaxLengthNotString = Error("SPO0060");

    public static readonly DiagnosticDescriptor MaxLengthOutOfRange = Error("SPO0061");

    public static readonly DiagnosticDescriptor SequentialWrongType = Error("SPO0062");

    public static readonly DiagnosticDescriptor SequentialNotAField = Error("SPO0063");

    public static readonly DiagnosticDescriptor SeriesFieldUnknown = Error("SPO0064");

    public static readonly DiagnosticDescriptor SeriesFieldUnsupported = Error("SPO0065");

    public static readonly DiagnosticDescriptor SeriesFieldTwice = Error("SPO0066");

    public static readonly DiagnosticDescriptor SeriesTooManyFields = Error("SPO0067");

    public static readonly DiagnosticDescriptor AssignWhenNotBool = Error("SPO0068");

    public static readonly DiagnosticDescriptor ReferenceToCompanyOwned = Error("SPO0069");

    public static readonly DiagnosticDescriptor LinkAcrossCompanyOwnership = Error("SPO0070");

    public static readonly DiagnosticDescriptor GlobalFilterNameTwice = Error("SPO0071");

    public static readonly DiagnosticDescriptor GlobalFilterNotAFilterProperty = Error("SPO0072");

    public static readonly DiagnosticDescriptor GlobalFilterWithoutName = Error("SPO0073");

    public static readonly DiagnosticDescriptor SqlResultShape = Error("SPO0074");

    public static readonly DiagnosticDescriptor SqlResultMemberType = Error("SPO0075");

    public static readonly DiagnosticDescriptor SqlResultConstructor = Error("SPO0076");

    public static readonly DiagnosticDescriptor RawSqlTextFromValues = Warning("SPO0077");

    public static readonly DiagnosticDescriptor MissingMapInheritance = Error("SPO0078");

    public static readonly DiagnosticDescriptor HierarchySettingOnDerived = Error("SPO0079");

    public static readonly DiagnosticDescriptor HierarchyFieldClash = Error("SPO0080");

    // Card P1.F20.1 (D-135): [SpoDatabaseKey] on a class whose key a database cannot generate.
    public static readonly DiagnosticDescriptor DatabaseKeyType = Error("SPO0182");

    // Card P1.F20.3a (D-135): the legacy columns of [SpoLegacyColumns].
    public static readonly DiagnosticDescriptor LegacyColumnName = Error("SPO0183");

    public static readonly DiagnosticDescriptor DeleteMarkerWithoutSoftDelete = Error("SPO0184");

    // Card P1.F20.3b (D-135).
    public static readonly DiagnosticDescriptor LockCounterWithoutVersioning = Error("SPO0185");

    // Card P1.F20.6 (D-135): [SpoDatabaseValue].
    public static readonly DiagnosticDescriptor DatabaseValueNotAllowed = Error("SPO0186");

    public static readonly DiagnosticDescriptor DatabaseValueShape = Error("SPO0187");

    public static readonly DiagnosticDescriptor StaticEntity = Error("SPO0081");

    public static readonly DiagnosticDescriptor InvalidBaseClass = Error("SPO0082");

    public static readonly DiagnosticDescriptor BaseClassCarries = Error("SPO0083");

    public static readonly DiagnosticDescriptor BaseClassInsideHierarchy = Error("SPO0084");

    public static readonly DiagnosticDescriptor LowFieldNumberUnderOwnedParent = Warning("SPO0085");

    public static readonly DiagnosticDescriptor SeriesFieldInOtherTable = Error("SPO0086");

    public static readonly DiagnosticDescriptor InvalidValueType = Error("SPO0087");

    public static readonly DiagnosticDescriptor UnsupportedValueMember = Error("SPO0088");

    public static readonly DiagnosticDescriptor NullableValueTypeWithoutRequiredMember = Error("SPO0089");

    public static readonly DiagnosticDescriptor CommitInLoop = Warning("SPO0090");

    public static readonly DiagnosticDescriptor PagedServerCollection = Warning("SPO0091");

    public static readonly DiagnosticDescriptor IndexOnUnboundedText = Warning("SPO0092");

    public static readonly DiagnosticDescriptor IndexOnCollection = Error("SPO0093");

    public static readonly DiagnosticDescriptor IndexOptOutNotAllowed = Error("SPO0094");

    // Card P1.F5c.9: hand-written navigations.
    public static readonly DiagnosticDescriptor ReferenceBackingField = Error("SPO0095");

    public static readonly DiagnosticDescriptor HandWrittenNavigationInvalid = Error("SPO0096");

    public static readonly DiagnosticDescriptor ViewClass = Error("SPO0098");

    public static readonly DiagnosticDescriptor ViewBase = Error("SPO0099");

    public static readonly DiagnosticDescriptor ViewId = Error("SPO0100");

    public static readonly DiagnosticDescriptor ViewProperty = Error("SPO0101");

    public static readonly DiagnosticDescriptor ExistingViewIdColumn = Error("SPO0197");

    public static readonly DiagnosticDescriptor ExistingViewDefinition = Error("SPO0198");

    public static readonly DiagnosticDescriptor TrustedColumnDefault = Warning("SPO0199");

    public static readonly DiagnosticDescriptor ColumnDefaultPlacement = Error("SPO0200");

    public static readonly DiagnosticDescriptor SecretFieldExclusions = Error("SPO0201");
    public static readonly DiagnosticDescriptor ForeignKeyOptOutNotAllowed = Error("SPO0202");

    public static readonly DiagnosticDescriptor ExistingViewIdentifier = Error("SPO1003");

    public static readonly DiagnosticDescriptor ViewDefinition = Error("SPO0102");

    public static readonly DiagnosticDescriptor ViewProjection = Error("SPO0103");

    public static readonly DiagnosticDescriptor ViewKey = Error("SPO0104");

    public static readonly DiagnosticDescriptor ViewAssignment = Error("SPO0105");

    public static readonly DiagnosticDescriptor ViewCapture = Error("SPO0106");

    public static readonly DiagnosticDescriptor ViewConstant = Error("SPO0107");

    public static readonly DiagnosticDescriptor MalformedRegistry = Warning("SPO0097");

    public static readonly DiagnosticDescriptor RegistryMissing = Warning("SPO0194");

    public static readonly DiagnosticDescriptor RegistryRetired = Warning("SPO0195");

    public static readonly DiagnosticDescriptor RegistryStale = Warning("SPO0196");

    // Card P1.F16.1: personal and confidential fields (D-93).
    public static readonly DiagnosticDescriptor ProtectedId = Error("SPO0108");

    public static readonly DiagnosticDescriptor ProtectedReference = Error("SPO0109");

    public static readonly DiagnosticDescriptor ProtectedSequential = Error("SPO0110");

    public static readonly DiagnosticDescriptor ProtectedUnsupportedType = Error("SPO0111");

    public static readonly DiagnosticDescriptor NormalizeNotText = Error("SPO0112");

    public static readonly DiagnosticDescriptor BothProtectionAttributes = Error("SPO0113");

    public static readonly DiagnosticDescriptor PrivacyRetain = Error("SPO0114");

    public static readonly DiagnosticDescriptor DataSubjectNotEntity = Error("SPO0115");

    public static readonly DiagnosticDescriptor SubjectViaInvalid = Error("SPO0116");

    public static readonly DiagnosticDescriptor IndexOnProtectedField = Error("SPO0117");

    public static readonly DiagnosticDescriptor SubjectPathMissing = Error("SPO0118");

    public static readonly DiagnosticDescriptor SubjectPathSeveral = Error("SPO0119");

    // Card P1.F17.1: descriptions of personal data (D-94).
    public static readonly DiagnosticDescriptor PurposeInvalid = Error("SPO0170");

    public static readonly DiagnosticDescriptor RetentionInvalid = Error("SPO0171");

    public static readonly DiagnosticDescriptor RetentionNeedsPurpose = Error("SPO0172");

    public static readonly DiagnosticDescriptor RetentionNeedsCreatedAt = Error("SPO0173");

    public static readonly DiagnosticDescriptor RetentionSourceInvalid = Error("SPO0174");

    public static readonly DiagnosticDescriptor PrivacyRetentionFrom = Error("SPO0175");

    public static readonly DiagnosticDescriptor PurposeConflict = Error("SPO0176");

    public static readonly DiagnosticDescriptor PurposeCaseClash = Error("SPO0177");

    public static readonly DiagnosticDescriptor LegalBasisUndefined = Error("SPO0178");

    public static readonly DiagnosticDescriptor ExportExcludeMisplaced = Error("SPO0179");
    // Card P1.F5b.4: [SpoNonPersistent] classes.
    public static readonly DiagnosticDescriptor NonPersistentSetting = Error("SPO0120");

    public static readonly DiagnosticDescriptor NonPersistentHierarchy = Error("SPO0121");

    public static readonly DiagnosticDescriptor PersistentReferencesNonPersistent = Error("SPO0122");

    public static readonly DiagnosticDescriptor NonPersistentAndEntity = Error("SPO0123");

    // Card P1.F9.7 (D-187): the id of an update script is a constant.
    public static readonly DiagnosticDescriptor UpdateScriptIdMustBeConstant = Error("SPO0124");
    // Card P1.F15.1: audit attributes and data-subject key advice.
    public static readonly DiagnosticDescriptor AuditExcludeAndMask = Error("SPO0128");

    public static readonly DiagnosticDescriptor AuditMaskOnProtected = Warning("SPO0129");

    public static readonly DiagnosticDescriptor DataSubjectStringKey = Warning("SPO0130");
    // Card P1.F5e.1: [SpoDelayed]. The numbers start 20 above the highest of the main line, so a parallel branch does not collide.
    public static readonly DiagnosticDescriptor DelayedOnId = Error("SPO0144");

    public static readonly DiagnosticDescriptor DelayedNotAField = Error("SPO0145");

    public static readonly DiagnosticDescriptor DelayedOnReference = Error("SPO0146");

    public static readonly DiagnosticDescriptor DelayedOnSequential = Error("SPO0147");

    public static readonly DiagnosticDescriptor DelayedUnsupportedType = Error("SPO0148");

    public static readonly DiagnosticDescriptor DelayedNotGenerated = Error("SPO0149");

    // Card P1.F5e.8b (owner 2026-11-30): delayed base-class fields are not built yet, so they fail closed instead of becoming ordinary columns.
    public static readonly DiagnosticDescriptor DelayedOnBaseClass = Error("SPO0181");

    // Card P1.F5.12: [SpoNotCloned].
    public static readonly DiagnosticDescriptor NotClonedOnKey = Error("SPO0192");

    // Card P1.F5b.9: [SpoNotVersioned].
    public static readonly DiagnosticDescriptor NotVersionedOnSystemField = Error("SPO0188");

    public static readonly DiagnosticDescriptor NotVersionedNotAStoredField = Error("SPO0189");

    // Card P1.F5e.6: delayed groups.
    public static readonly DiagnosticDescriptor DelayedGroupOfOne = Error("SPO0190");

    public static readonly DiagnosticDescriptor DelayedGroupEmptyName = Error("SPO0191");

    public static readonly DiagnosticDescriptor GeneratedValueProperty = Error("SPO0193");

    // Card P1.F5e.2a: [SpoAlias].
    public static readonly DiagnosticDescriptor AliasNotBool = Error("SPO0150");

    public static readonly DiagnosticDescriptor AliasShape = Error("SPO0151");

    public static readonly DiagnosticDescriptor AliasIsField = Error("SPO0152");

    public static readonly DiagnosticDescriptor AliasClass = Error("SPO0153");

    public static readonly DiagnosticDescriptor AliasConstruct = Error("SPO0154");

    public static readonly DiagnosticDescriptor AliasCall = Error("SPO0155");

    public static readonly DiagnosticDescriptor AliasForeignMember = Error("SPO0156");

    public static readonly DiagnosticDescriptor AliasInputNotStored = Error("SPO0157");

    public static readonly DiagnosticDescriptor AliasOverAlias = Error("SPO0158");

    public static readonly DiagnosticDescriptor AliasInputReference = Error("SPO0159");

    public static readonly DiagnosticDescriptor AliasInputDelayed = Error("SPO0160");

    public static readonly DiagnosticDescriptor AliasInputProtected = Error("SPO0161");

    public static readonly DiagnosticDescriptor AliasInputType = Error("SPO0162");

    public static readonly DiagnosticDescriptor AliasComparison = Error("SPO0163");

    public static readonly DiagnosticDescriptor AliasOrdering = Error("SPO0164");

    public static readonly DiagnosticDescriptor AliasCondition = Error("SPO0165");

    public static readonly DiagnosticDescriptor AliasChecked = Error("SPO0166");

    public static readonly DiagnosticDescriptor AliasBytesCompared = Error("SPO0167");

    // Card P1.F5e.2b: value aliases, integer range proof, no long arithmetic.
    public static readonly DiagnosticDescriptor AliasIntOverflow = Error("SPO0168");

    public static readonly DiagnosticDescriptor AliasLongArithmetic = Error("SPO0169");
    // Card P1.F9.7 (D-187): the id of an update script is a constant.

    private static DiagnosticDescriptor Warning(string id) =>
        new(id, DiagnosticMessages.Localizable(id + "_Title"), DiagnosticMessages.Localizable(id + "_Message"),
            Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static DiagnosticDescriptor Error(string id) =>
        new(id, DiagnosticMessages.Localizable(id + "_Title"), DiagnosticMessages.Localizable(id + "_Message"),
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
