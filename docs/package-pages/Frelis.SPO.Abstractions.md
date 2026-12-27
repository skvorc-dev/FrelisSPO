# Frelis.SPO.Abstractions

Entity attributes, metadata and ObjectSpace contracts for a shared model library. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/objectspace.html).

Add this version from your local feed with `dotnet add package Frelis.SPO.Abstractions --version {version} --no-restore`, then restore using the feed.
Declare the model contract here. A consumer that builds the model also needs Core for generated metadata. In a project that owns the persisted classes, reference Core at build time.

```csharp
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

[SpoEntity("2d546b72-ea5a-4a2d-b0da-3f2a42039c72")]
public partial class Note : SPOBaseObject
{
    [SpoField(1)]
    public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}
```
