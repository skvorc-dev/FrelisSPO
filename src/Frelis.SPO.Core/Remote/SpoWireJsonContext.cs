using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>The source-generated <c>System.Text.Json</c> context of the middle-tier messages: no reflection, trimming and AOT safe (D-164).</summary>
/// <remarks>
/// Fail closed on read: an unknown member is refused (so a body cannot smuggle a tenant or any other field), a missing required member or a null
/// for a non-nullable one is refused, and protocol enums accept their names only.
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(SpoRemoteSessionRequest))]
[JsonSerializable(typeof(SpoRemoteSession))]
[JsonSerializable(typeof(SpoRemoteItem))]
[JsonSerializable(typeof(SpoRemoteRead))]
[JsonSerializable(typeof(SpoRemoteRows))]
[JsonSerializable(typeof(SpoRemoteScalar))]
[JsonSerializable(typeof(SpoRemoteScalarAnswer))]
[JsonSerializable(typeof(SpoChangeSet))]
[JsonSerializable(typeof(SpoRemoteCommitAnswer))]
[JsonSerializable(typeof(SpoRemoteOutcomeRequest))]
[JsonSerializable(typeof(SpoRemoteOutcome))]
[JsonSerializable(typeof(SpoRemotePermissionsRequest))]
[JsonSerializable(typeof(SpoRemotePermissions))]
[JsonSerializable(typeof(SpoRemoteFileRequest))]
[JsonSerializable(typeof(SpoRemoteUploadRequest))]
[JsonSerializable(typeof(SpoRemoteUploadAnswer))]
[JsonSerializable(typeof(SpoWireError))]
internal sealed partial class SpoWireJsonContext : JsonSerializerContext;
