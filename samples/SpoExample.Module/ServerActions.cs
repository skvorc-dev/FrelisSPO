using System.Text.Json.Serialization;

namespace SpoExample.Module;

// The business objects need no wire types. These records are only the arguments and results of one named server action and
// of the sample's own sign-in: what a remote ObjectSpace refuses or must run on the server.

/// <summary>Arguments of the named server action <c>MarkPaid</c>.</summary>
public sealed record MarkPaidArgs(long Number);

/// <summary>Result of <c>MarkPaid</c>: the order as the server left it.</summary>
public sealed record MarkPaidResult(long Number, string Status, decimal Total);

/// <summary>Body of the application's own sign-in, <c>POST /auth/login</c>.</summary>
public sealed record LoginRequest(string User, string Password);

/// <summary>The sign-in answer: a JWT the client sends as the bearer token.</summary>
public sealed record LoginResponse(string Token);

/// <summary>Source-generated JSON for the action's arguments and result; no reflection, so it works trimmed and AOT.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MarkPaidArgs))]
[JsonSerializable(typeof(MarkPaidResult))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(LoginResponse))]
public sealed partial class SampleJson : JsonSerializerContext;
