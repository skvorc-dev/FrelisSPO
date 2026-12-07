namespace Frelis.SPO.Abstractions.Entities;

/// <summary>One rejection a saving or deleting hook raised: the object and the application's code and message.</summary>
internal readonly record struct SpoHookRejection(SPOLiteObject Entity, string Code, string Message, string? PropertyName = null);
