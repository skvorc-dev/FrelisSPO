# ID completion trial

**Status: specified, not implemented.**

The IDE actions for assigning entity IDs, choosing field numbers and synchronizing the ID registry are already available from the analyzer package. The completion trial exercises a separate Roslyn entry point, invoked at the caret before a diagnostic or code action is needed.

**This is a record of a trial, not a procedure you can repeat from this repository.** The trial assembly and the fixture used
for it are not part of the repository, and no source or download location is published here. The steps below describe what a
Visual Studio check would need; they cannot be run until a trial project is written or added.

## Workspace result

The Linux trial built a .NET Standard 2.0 analyzer against Roslyn 5.0.0 NuGet packages and used the Roslyn 5.0.0 workspace and C# completion assemblies bundled with .NET SDK 10.0.116. An isolated workspace added the experimental assembly to the project as an `AnalyzerFileReference`. The workspace loaded the assembly once and offered these items when completion was invoked:

- A UUIDv7 between the quotes of an empty `[SpoEntity("")]` argument. A repeat invocation offered a different UUIDv7.
- The number 2 inside `[SpoField()]` in a class with field numbers 1 and 3.

Both items produced the expected attribute text when committed. A separate .NET 10 fixture built with zero warnings using an MSBuild analyzer reference. The assembly was absent before analyzer discovery. A project with no analyzer reference offered neither custom item. An independent control that explicitly composed the assembly in the workspace offered both items. Roslyn's [completion provider manager](https://github.com/dotnet/roslyn/blob/main/src/Features/Core/Portable/Completion/CompletionService.ProviderManager.cs) describes both discovery paths.

The trial uses a small fixture for choosing numbers. The production IDE action checks the model hierarchy and registry, including retired and reserved numbers. Visual Studio on Windows still needs a manual check before a completion provider can be added to the package.

## Visual Studio acceptance

1. Build the trial assembly for .NET Standard 2.0 against Roslyn 5.0.0. Use a Visual Studio installation with compatible Roslyn assemblies and record the versions.
2. In a separate C# project, add the trial DLL with an MSBuild `Analyzer` item. Leave VSIX extensions and explicit MEF registration out of the setup so the trial exercises project analyzer discovery.
3. Put the caret inside the empty quotes of `[SpoEntity("")]` and invoke completion. Confirm the item is UUIDv7, commit it, and confirm the attribute still parses. Clear the value and repeat to check that the UUID changes.
4. Put the caret inside `[SpoField()]` in the fixture with fields 1 and 3. Invoke completion and commit 2. Confirm the resulting attribute parses.
5. Remove the trial analyzer reference and reopen the project. Confirm both trial items are absent.

Record the Visual Studio version and what happened at both completion positions. The existing IDE actions cover ID allocation while this check is pending.
