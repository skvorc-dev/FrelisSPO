using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using SmokeLibrary;

// The definition loads the model library, whose generated initializer registers the providers it references.
var definition = new SpoModelBuilder().AddModule<LibraryModule>().Define();

using (var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseProvider("sqlite", SpoProviderSettings.FromConnectionString("Data Source=:memory:")))))
{
    using (var writer = factory.CreateObjectSpace())
    {
        writer.CreateObject<LibraryNote>("library-note").Text = "by key";
        writer.CommitChanges();
    }

    using var reader = factory.CreateObjectSpace();
    if (reader.GetObjectByKey<LibraryNote>("library-note")?.Text != "by key")
    {
        Console.Error.WriteLine("Package smoke test failed: the row written through the sqlite key was not read back.");
        return 1;
    }
}

try
{
    using var unknown = SpoDataLayers.Create(d => d.Default(definition, o => o.UseProvider("nosuch", SpoProviderSettings.FromConnectionString("Data Source=:memory:"))));
    Console.Error.WriteLine("Package smoke test failed: an unknown provider key was accepted.");
    return 1;
}
catch (SpoModelException error) when (error.Code == SpoModelException.UnknownProviderKey)
{
    if (!error.Message.Contains("sqlite", StringComparison.Ordinal))
    {
        Console.Error.WriteLine("Package smoke test failed: the unknown-key error does not list the registered keys.");
        return 1;
    }
}

Console.WriteLine("Package smoke test passed (provider by key): the app references only its model library and chose SQLite by key.");
return 0;
