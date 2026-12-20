using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Example.Sales_Order;

var definition = new SpoModelBuilder().AddModule<NotesModule>().Define();
using var factory = SpoDataLayers.Create(layers =>
    layers.Default(definition, options => options.UseSqlite("Data Source=notes.db")));

Guid noteId;
using (var write = factory.CreateObjectSpace())
{
    var note = write.CreateObject<Note>();
    note.Text = "Your first note";
    write.CommitChanges();
    noteId = note.Id;
}

using var read = factory.CreateObjectSpace();
var saved = read.GetObjectByKey<Note>(noteId) ?? throw new InvalidOperationException("The saved note was not found.");
Console.WriteLine($"Saved and reloaded: {saved.Text}");
