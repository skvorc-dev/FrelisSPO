using Android.App;
using Android.OS;
using Android.Widget;
using Frelis.SPO.Samples.Platforms;

namespace Frelis.SPO.Samples.Platforms.Phone;

/// <summary>Runs the round trip once and shows the result; the server address comes from the intent extra <c>server</c>
/// (<c>adb shell am start -n dev.frankenspo.platforms/.MainActivity --es server http://192.0.2.10:5080/spo/</c>), else the emulator's host.</summary>
[Activity(Name = "dev.frankenspo.platforms.MainActivity", Label = "SPO platforms", MainLauncher = true, Exported = true)]
public sealed class MainActivity : Activity
{
    protected override async void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var view = new TextView(this) { Text = "RUNNING" };
        SetContentView(view);
        var address = Intent?.GetStringExtra("server") ?? "http://10.0.2.2:5080/spo/";
        string result;
        try
        {
            result = await PlatformRoundTrip.RunAsync(new Uri(address));
        }
        catch (Exception e)
        {
            result = "ROUNDTRIP FAILED: " + e;
        }
        view.Text = result;
        global::Android.Util.Log.Info("SpoPlatforms", result); // `adb logcat -s SpoPlatforms` shows the line
    }
}
