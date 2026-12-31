using System.Reflection;
using Microsoft.Data.SqlClient;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// Builds the <see cref="SqlException"/> a server raises, without a server. The driver has no public constructor for it, so this uses
/// reflection over its internal factory; the unit test <c>SqlServerTestErrorsTests</c> fails (no server needed) if the driver changes shape.
/// </summary>
internal static class SqlServerTestErrors
{
    public static SqlException Create(int number, byte severity = 0, string message = "test error")
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var assembly = typeof(SqlException).Assembly;
        var errorType = typeof(SqlError);

        // The widest SqlError constructor; every argument gets the number, a text, or a default of its type.
        var errorConstructor = errorType.GetConstructors(all).OrderByDescending(c => c.GetParameters().Length).First();
        var arguments = errorConstructor.GetParameters().Select(p => p.ParameterType switch
        {
            var t when t == typeof(int) && p.Name == "infoNumber" => (object?)number,
            var t when t == typeof(byte) && p.Name == "errorClass" => severity,
            var t when t == typeof(string) => p.Name == "errorMessage" ? message : "test",
            var t when t == typeof(Exception) => null,
            var t when t.IsValueType => Activator.CreateInstance(t),
            _ => null,
        }).ToArray();
        var error = (SqlError)errorConstructor.Invoke(arguments);

        var collectionType = assembly.GetType("Microsoft.Data.SqlClient.SqlErrorCollection", throwOnError: true)!;
        var collection = Activator.CreateInstance(collectionType, all, null, null, null)!;
        collectionType.GetMethod("Add", all)!.Invoke(collection, [error]);

        var create = typeof(SqlException).GetMethods(all)
            .First(m => m.Name == "CreateException" && m.GetParameters()[0].ParameterType == collectionType && m.GetParameters().Length == 2);
        return (SqlException)create.Invoke(null, [collection, "16.0.0"])!;
    }
}
