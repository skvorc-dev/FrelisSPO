using System.Runtime.CompilerServices;
using Foundation;
using UIKit;

namespace Frelis.SPO.Tests.PlatformSmoke;

/// <summary>Runs the shared smoke once from the simulator scene.</summary>
[Register("SmokeSceneDelegate")]
public sealed class SmokeSceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    private static int started;

    /// <summary>The window for this UIKit scene.</summary>
    [Export("window")]
    public UIWindow? Window { get; set; }

    /// <summary>Connects the scene and starts the SQLite smoke.</summary>
    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        if (scene is not UIWindowScene windowScene)
            return;

        var window = new UIWindow(windowScene) { RootViewController = new UIViewController() };
        Window = window;
        window.MakeKeyAndVisible();
        if (Interlocked.Exchange(ref started, 1) == 0)
            _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var path = Path.Combine(directory, $"spo-smoke-{Guid.NewGuid():N}.db");
        var resultFile = Path.Combine(directory, "spo-platform-smoke-result.txt");
        string result;
        try
        {
            Directory.CreateDirectory(directory);
            if (RuntimeFeature.IsDynamicCodeSupported || RuntimeFeature.IsDynamicCodeCompiled)
                throw new InvalidOperationException("The iOS smoke must use ahead-of-time compiled code.");
            try
            {
                result = "OK " + await SqliteSmoke.RunAsync(path);
            }
            finally
            {
                File.Delete(path);
            }
        }
        catch (Exception failure)
        {
            result = "FAILED " + failure;
        }

        // The simulator runner reads the complete result from the app's own data container.
        var temporary = resultFile + ".tmp";
        File.WriteAllText(temporary, result + "\n");
        File.Move(temporary, resultFile, overwrite: true);
        Console.WriteLine(result);
    }
}
