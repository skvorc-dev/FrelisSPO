using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Frelis.SPO.Generators.Registry;
using Frelis.SPO.Generators.Resources;

namespace Frelis.SPO.Generators;

// The id registry file (card P1.F2c-2.1a, D-97): one additional file named spo-ids.json, its mode from the SpoIdRegistry MSBuild
// property (build/Frelis.SPO.Core.props wires both for package consumers). This card reads the file and reports a file that is not
// the fixed shape; the checks against the code come with P1.F2c-2.1b and take the registry model this step already parses.

public sealed partial class SpoMetadataGenerator
{
    private const string RegistryFileName = "spo-ids.json";
    private const string RegistryModeProperty = "build_property.SpoIdRegistry";

    private void InitializeIdRegistry(IncrementalGeneratorInitializationContext context)
    {
        // One registry per solution, found by walking up from the project folder or named by SpoIdRegistryPath: either way the props
        // adds it as an additional file, so the step knows it by its name. The parsed text is equatable and never combined with the
        // whole compilation, so an unchanged registry keeps the step cached (card P1.F2c-2.1b).
        var registry = context.AdditionalTextsProvider
            .Where(static text => string.Equals(Path.GetFileName(text.Path), RegistryFileName, StringComparison.Ordinal))
            .Select(static (text, cancellationToken) =>
            {
                var source = text.GetText(cancellationToken);
                var read = IdRegistryReader.Read(source?.ToString() ?? string.Empty);
                // The line and column of the first violation, in the registry file itself; the reader gives the offset only.
                var position = source is null || !read.IsMalformed ? new LinePosition(0, 0) : source.Lines.GetLinePosition(read.Offset);
                return (text.Path, read, position);
            })
            .Collect();
        var mode = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) => options.GlobalOptions.TryGetValue(RegistryModeProperty, out var value) ? value : null);
        context.RegisterSourceOutput(registry.Combine(mode), static (spc, input) => ReportRegistry(spc, input.Left, input.Right));
    }

    private static void ReportRegistry(SourceProductionContext spc, ImmutableArray<(string Path, RegistryRead Read, LinePosition Position)> files, string? modeProperty)
    {
        var mode = IdRegistryModes.Of(modeProperty, files.Length > 0);
        if (mode == IdRegistryMode.Off)
            return;
        foreach (var file in files)
            if (file.Read.IsMalformed)
            {
                // The location carries the line and column of the first violation; the message its reason, in the developer's language.
                var location = Location.Create(file.Path, new TextSpan(file.Read.Offset, 0), new LinePositionSpan(file.Position, file.Position));
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.MalformedRegistry, location,
                    mode == IdRegistryMode.Enforce ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                    null, null, DiagnosticMessages.Get("SPO0097_Reason" + file.Read.Reason)));
            }
    }
}
