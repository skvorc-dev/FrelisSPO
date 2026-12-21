using System.Text;
using Frelis.SPO.Mcp;
using Frelis.SPO.Mcp.Model;

Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (ModelInputs.Parse(args) is not { } modelInputs)
{
    Console.Error.WriteLine("Run frelis-spo-mcp with optional --model-assembly PATH --model-factory Type::Method and --id-registry PATH.");
    return 2;
}

var protocolOutput = Console.Out;
Console.SetOut(TextWriter.Null); // A model factory owns its application code; reserve stdout for protocol replies.
var server = new McpServer(DocumentationCatalog.Load(), new ModelCatalog(modelInputs), Console.In, protocolOutput);
await server.RunAsync();
return 0;
