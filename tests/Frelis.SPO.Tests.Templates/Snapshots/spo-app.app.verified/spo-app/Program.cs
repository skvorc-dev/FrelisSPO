using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Example.Sales_Order;

var definition = new SpoModelBuilder().AddModule<Example_Sales_OrderModule>().Define();
using var factory = SpoDataLayers.Create(layers =>
    layers.Default(definition, options => options.UseSqlite("Data Source=Example_Sales_Order.db")));

Guid noteId;
using (var write = factory.CreateObjectSpace())
{
    var note = write.CreateObject<TextNote>();
    note.Text = "Your first note";
    write.CommitChanges();
    noteId = note.Id;
}

using var read = factory.CreateObjectSpace();
var saved = read.GetObjectByKey<TextNote>(noteId) ?? throw new InvalidOperationException("The saved note was not found.");
Console.WriteLine($"Saved and reloaded: {saved.Text}");
