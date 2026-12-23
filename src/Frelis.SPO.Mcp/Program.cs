using System.Text;
using Frelis.SPO.Mcp;
using Frelis.SPO.Mcp.Development;
using Frelis.SPO.Mcp.Model;

Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (ModelInputs.Parse(args) is not { } modelInputs)
{
    Console.Error.WriteLine("Invalid MCP startup options. Configure the model, registry, previews or development SQLite file as described in the tool README.");
    return 2;
}

var protocolOutput = Console.Out;
Console.SetOut(TextWriter.Null); // A model factory owns its application code; reserve stdout for protocol replies.
var models = new ModelCatalog(modelInputs);
var previews = new DevelopmentPreviews(modelInputs, models);
var reads = new DevelopmentRead(modelInputs, models);
var server = new McpServer(DocumentationCatalog.Load(), models, previews, reads, Console.In, protocolOutput);
await server.RunAsync();
return 0;
