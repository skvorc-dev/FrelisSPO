using Android.App;
using Android.OS;
using Android.Util;

namespace Frelis.SPO.Tests.PlatformSmoke;

[Activity(Name = "dev.frelisspo.smoke.MainActivity", Label = "Frelis SPO smoke", MainLauncher = true, Exported = true)]
public sealed class MainActivity : Activity
{
    protected override async void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var run = Intent?.GetStringExtra("run") ?? "manual";
        var result = "FAILED prepare database";
        try
        {
            var directory = CacheDir?.AbsolutePath ?? throw new InvalidOperationException("Missing application cache directory.");
            var path = Path.Combine(directory, $"spo-smoke-{Guid.NewGuid():N}.db");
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
        Log.Info("SpoPlatformSmoke", $"{run} {result}");
        Finish();
    }
}
