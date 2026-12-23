; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPO0001 | Frelis.SPO | Error | Entity class must be partial
SPO0002 | Frelis.SPO | Error | Entity ID missing or not a GUID
SPO0003 | Frelis.SPO | Error | Entity ID used twice
SPO0004 | Frelis.SPO | Error | Invalid [SpoField] number
SPO0005 | Frelis.SPO | Error | Unsupported property type
SPO0006 | Frelis.SPO | Error | Persistent property needs getter and setter
SPO0007 | Frelis.SPO | Error | Generic entity not supported
SPO0008 | Frelis.SPO | Error | Entity must be a class
SPO0009 | Frelis.SPO | Error | Unsupported enum underlying type
SPO0010 | Frelis.SPO | Error | Unsupported entity base class
SPO0011 | Frelis.SPO | Error | Field number reserved for the framework
SPO0012 | Frelis.SPO | Warning | Abstract entity class without a derived class
SPO0013 | Frelis.SPO | Error | Entity member hides a base member
SPO0014 | Frelis.SPO | Error | Module class name must end in Module
SPO0017 | Frelis.SPO | Error | Key must be a non-nullable Guid, string, int or long
SPO0025 | Frelis.SPO | Error | Navigation property must be partial
SPO0029 | Frelis.SPO | Error | Association target is not an entity
SPO0032 | Frelis.SPO | Error | Invalid navigation declaration
SPO0034 | Frelis.SPO | Error | [SpoPrecision] on a property that is not a decimal
SPO0035 | Frelis.SPO | Error | [SpoPrecision] precision or scale out of range
SPO0036 | Frelis.SPO | Error | A [SpoMigration] class cannot be registered
SPO0037 | Frelis.SPO | Error | Invalid [SpoMigration] arguments
SPO0038 | Frelis.SPO | Error | Two migrations of one stream have the same version
SPO0039 | Frelis.SPO | Error | [SpoEnumFormat] on a property that is not an enum, or with an undefined format
SPO0041 | Frelis.SPO | Error | [SpoSoftDelete], [SpoVersioning] or a system column name on a lite entity
SPO0042 | Frelis.SPO | Error | Changes of a persistent property are not tracked (a setter without SetPropertyValue, or a non-partial auto-property)
SPO0043 | Frelis.SPO | Error | Entity ID already used in a referenced assembly
SPO0044 | Frelis.SPO | Warning | A lifecycle hook overrides only the async form
SPO0045 | Frelis.SPO | Warning | Two referenced assemblies use the same entity ID
SPO0046 | Frelis.SPO | Error | [DefaultProperty] names a member that is not a persistent property
SPO0047 | Frelis.SPO | Warning | An entity object is created with new
SPO0048 | Frelis.SPO | Error | Collection without a reference on the other class
SPO0049 | Frelis.SPO | Error | Association name used twice in one class
SPO0050 | Frelis.SPO | Error | Invalid [SpoKeyOf] property
SPO0051 | Frelis.SPO | Error | Unique on a collection
SPO0052 | Frelis.SPO | Error | Reference without [SpoField]
SPO0053 | Frelis.SPO | Error | Key type of the association target is not known
SPO0054 | Frelis.SPO | Error | Lock on a hook that is not a server saving hook
SPO0055 | Frelis.SPO | Error | [SpoIndex] names a member that is not a persistent property
SPO0056 | Frelis.SPO | Error | [SpoIndex] names a property twice
SPO0057 | Frelis.SPO | Error | Two indexes with the same name
SPO0058 | Frelis.SPO | Error | [SpoIndex] without a property
SPO0059 | Frelis.SPO | Error | NotDeleted on a class without soft delete
SPO0060 | Frelis.SPO | Error | [SpoMaxLength] on a property that is not a string
SPO0061 | Frelis.SPO | Error | [SpoMaxLength] length out of range
SPO0062 | Frelis.SPO | Error | [SpoSequential] on a property that is not an int or a long
SPO0063 | Frelis.SPO | Error | [SpoSequential] on a property that is not a field of the class
SPO0064 | Frelis.SPO | Error | SeriesBy names a property that is not a stored field
SPO0065 | Frelis.SPO | Error | SeriesBy names a nullable property or one of an unsupported type
SPO0066 | Frelis.SPO | Error | SeriesBy names a property twice or the number itself
SPO0067 | Frelis.SPO | Error | SeriesBy names more than four properties
SPO0068 | Frelis.SPO | Error | AssignWhen does not name a bool property
SPO0069 | Frelis.SPO | Error | A class that is not company-owned references a company-owned class
SPO0070 | Frelis.SPO | Error | A many-to-many association joins a company-owned class with one that is not
SPO0071 | Frelis.SPO | Error | A global query filter name is used twice on a class chain
SPO0072 | Frelis.SPO | Error | [SpoGlobalFilter] is not on a static SpoFilter property
SPO0073 | Frelis.SPO | Error | A global query filter has no name
SPO0074 | Frelis.SPO | Error | A [SpoSqlResult] type is not a top-level, non-generic, partial class or record
SPO0075 | Frelis.SPO | Error | A [SpoSqlResult] member has a type that is not a supported scalar
SPO0076 | Frelis.SPO | Error | A [SpoSqlResult] type has no single constructor with parameters and no public parameterless constructor with settable properties
SPO0077 | Frelis.SPO | Warning | The string overload of a raw SQL call is given text with values mixed into it
SPO0078 | Frelis.SPO | Error | A derived persistent class needs [SpoMapInheritance]
SPO0079 | Frelis.SPO | Error | Soft delete, versioning, base-object switches or company ownership on a derived class
SPO0080 | Frelis.SPO | Error | Field number already used in the hierarchy
SPO0081 | Frelis.SPO | Error | Entity class must not be static
SPO0082 | Frelis.SPO | Error | Invalid [SpoBaseClass] class
SPO0083 | Frelis.SPO | Error | A [SpoBaseClass] class cannot carry an entity attribute, a setting or an association
SPO0084 | Frelis.SPO | Error | A [SpoBaseClass] class derives from a persistent class
SPO0085 | Frelis.SPO | Warning | Field number below 1000 under a FrankenSPO class
SPO0086 | Frelis.SPO | Error | SeriesBy names a field stored in another table of the hierarchy
SPO0087 | Frelis.SPO | Error | A complex value type is not a readonly record struct or sealed record, has no members, or a member has a bad number or a setter
SPO0088 | Frelis.SPO | Error | A member of a complex value type is not a scalar (reference, collection, nested value type, sequential, key or unsupported type)
SPO0089 | Frelis.SPO | Error | A nullable property of a complex value type needs a member that cannot be null
SPO0090 | Frelis.SPO | Warning | CommitChanges or CommitChangesAsync on every pass of a loop
SPO0091 | Frelis.SPO | Warning | The definition of a server-mode collection pages or materializes the query
SPO0092 | Frelis.SPO | Warning | An index includes a string column without [SpoMaxLength]
SPO0093 | Frelis.SPO | Error | [SpoIndex] names a collection, which has no column
SPO0094 | Frelis.SPO | Error | Index = false on a collection or a unique reference
SPO0095 | Frelis.SPO | Error | A reference passes something to SetPropertyValue by ref that is not a field of its class
SPO0096 | Frelis.SPO | Error | A hand-written navigation does not go through the base-class accessors
SPO0098 | Frelis.SPO | Error | Invalid view class
SPO0099 | Frelis.SPO | Error | Invalid view base class
SPO0100 | Frelis.SPO | Error | Invalid view ID
SPO0101 | Frelis.SPO | Error | Invalid view property
SPO0102 | Frelis.SPO | Error | Invalid view definition
SPO0103 | Frelis.SPO | Error | Invalid view projection
SPO0104 | Frelis.SPO | Error | Missing or nullable view key
SPO0105 | Frelis.SPO | Error | Invalid view property assignment
SPO0106 | Frelis.SPO | Error | Captured value in view definition
SPO0107 | Frelis.SPO | Error | Non-constant value in view definition
SPO0097 | Frelis.SPO | Warning | The id registry file is malformed
SPO0108 | Frelis.SPO | Error | [SpoGdpr] or [SpoPrivacy] on Id
SPO0109 | Frelis.SPO | Error | [SpoGdpr] or [SpoPrivacy] on a reference that is not a file property, a collection or a key property
SPO0110 | Frelis.SPO | Error | [SpoGdpr] or [SpoPrivacy] on a sequential number or one of its series fields
SPO0111 | Frelis.SPO | Error | [SpoGdpr] or [SpoPrivacy] on a type that is not encrypted
SPO0112 | Frelis.SPO | Error | Normalize on a searchable field that is not a string
SPO0113 | Frelis.SPO | Error | [SpoGdpr] and [SpoPrivacy] on one property
SPO0114 | Frelis.SPO | Error | Retain on [SpoPrivacy]
SPO0115 | Frelis.SPO | Error | [SpoDataSubject] on a class that is not persistent
SPO0116 | Frelis.SPO | Error | SubjectVia is unknown or ambiguous
SPO0117 | Frelis.SPO | Error | [SpoIndex] on a protected field that is not searchable
SPO0118 | Frelis.SPO | Error | No path to a data subject
SPO0119 | Frelis.SPO | Error | Several paths to a data subject need SubjectVia
SPO0170 | Frelis.SPO | Error | Invalid purpose
SPO0171 | Frelis.SPO | Error | Invalid retention
SPO0172 | Frelis.SPO | Error | Retention without a purpose
SPO0173 | Frelis.SPO | Error | Retention needs a date to count from
SPO0174 | Frelis.SPO | Error | Retention source is not a stored date field
SPO0175 | Frelis.SPO | Error | Retention source, legal basis or export setting on [SpoPrivacy]
SPO0176 | Frelis.SPO | Error | One purpose has two retentions or legal bases
SPO0177 | Frelis.SPO | Error | Purposes differ only by case
SPO0178 | Frelis.SPO | Error | Legal basis is not defined
SPO0179 | Frelis.SPO | Error | [SpoExportExclude] in the wrong place
SPO0120 | Frelis.SPO | Error | A non-persistent class has a storage setting
SPO0121 | Frelis.SPO | Error | A non-persistent class shares an inheritance chain with a persistent one
SPO0122 | Frelis.SPO | Error | A persistent class refers to a non-persistent class
SPO0123 | Frelis.SPO | Error | A class is both persistent and non-persistent
SPO0124 | Frelis.SPO | Error | The id of an update script is not a constant
SPO0128 | Frelis.SPO | Error | [SpoAuditExclude] and [SpoAuditMask] on one property
SPO0129 | Frelis.SPO | Warning | [SpoAuditMask] is redundant on a [SpoGdpr] or [SpoPrivacy] property
SPO0130 | Frelis.SPO | Warning | [SpoDataSubject] class uses a string key; prefer a Guid key because keys remain readable in the audit log
SPO0144 | Frelis.SPO | Error | [SpoDelayed] on Id
SPO0145 | Frelis.SPO | Error | [SpoDelayed] on a property that is not a [SpoField] property
SPO0146 | Frelis.SPO | Error | [SpoDelayed] on a reference or a key property
SPO0147 | Frelis.SPO | Error | [SpoDelayed] on a sequential number
SPO0148 | Frelis.SPO | Error | [SpoDelayed] on a type whose default value could be mistaken for data
SPO0149 | Frelis.SPO | Error | [SpoDelayed] on a property that is not a generated partial property
SPO0150 | Frelis.SPO | Error | [SpoAlias] on a property of an unsupported type
SPO0151 | Frelis.SPO | Error | [SpoAlias] on a property that is not a get-only, expression-bodied instance property
SPO0152 | Frelis.SPO | Error | [SpoAlias] on a [SpoField] property
SPO0153 | Frelis.SPO | Error | [SpoAlias] on a class that is not an entity class
SPO0154 | Frelis.SPO | Error | Alias uses a construct it cannot translate
SPO0155 | Frelis.SPO | Error | Alias calls a method
SPO0156 | Frelis.SPO | Error | Alias reads a member that is not a property of its own class
SPO0157 | Frelis.SPO | Error | Alias reads a property that is not a [SpoField] property of its own class
SPO0158 | Frelis.SPO | Error | Alias references another alias in a cycle
SPO0159 | Frelis.SPO | Error | Alias reads a reference
SPO0160 | Frelis.SPO | Error | Alias reads a delayed property
SPO0161 | Frelis.SPO | Error | Alias reads a protected property
SPO0162 | Frelis.SPO | Error | Alias reads a property of a type that is not a single-column scalar
SPO0163 | Frelis.SPO | Error | Alias comparison without a stored property on one side
SPO0164 | Frelis.SPO | Error | Alias orders values that compare only for equality
SPO0165 | Frelis.SPO | Error | Alias uses a constant as a condition
SPO0166 | Frelis.SPO | Error | Alias uses checked or unchecked
SPO0167 | Frelis.SPO | Error | Alias compares a byte array with something other than null
SPO0168 | Frelis.SPO | Error | Alias integer arithmetic is not proven to stay in the 32-bit int range
SPO0169 | Frelis.SPO | Error | Alias arithmetic on 64-bit long is not allowed
SPO0181 | Frelis.SPO | Error | [SpoDelayed] on a property of a [SpoBaseClass] class
SPO0182 | Frelis.SPO | Error | [SpoDatabaseKey] on a class whose key is not an int or a long
SPO0183 | Frelis.SPO | Error | A legacy column name of [SpoLegacyColumns] is not an identifier
SPO0184 | Frelis.SPO | Error | A legacy delete marker on a class that switches soft delete off
SPO0185 | Frelis.SPO | Error | A legacy lock counter on a class that switches versioning off
SPO0186 | Frelis.SPO | Error | [SpoDatabaseValue] on Id, a reference, a sequential, delayed or protected property, a value type, or a class that stores nothing of its own
SPO0187 | Frelis.SPO | Error | [SpoDatabaseValue] on a property that is not a guarded get-only property with [SpoField]
SPO0188 | Frelis.SPO | Error | [SpoNotVersioned] on a system property
SPO0189 | Frelis.SPO | Error | [SpoNotVersioned] on a property that is not a stored field
SPO0190 | Frelis.SPO | Error | A [SpoDelayed] group with one member
SPO0191 | Frelis.SPO | Error | A [SpoDelayed] group with an empty name
SPO0192 | Frelis.SPO | Error | [SpoNotCloned] on a key
SPO0193 | Frelis.SPO | Error | A value property needs an explicit backing-field setter
SPO0194 | Frelis.SPO | Warning | Declaration missing from the ID registry
SPO0195 | Frelis.SPO | Warning | Declaration reuses a retired ID or field number
SPO0196 | Frelis.SPO | Warning | Active ID registry entry no longer exists in code
SPO0197 | Frelis.SPO | Error | An existing view is missing a valid IdColumn
SPO0198 | Frelis.SPO | Error | An existing view also declares a Define member
SPO0199 | Frelis.SPO | Warning | A declared default is trusted SQL emitted in schema DDL
SPO0200 | Frelis.SPO | Error | A declared column default is not on a stored field
SPO0201 | Frelis.SPO | Error | A secret field requires export and audit exclusions or a reasoned exemption
SPO0202 | Frelis.SPO | Error | Foreign-key suppression requires a stored reference
SPO1003 | Frelis.SPO | Error | An existing view contains an invalid SQL identifier
