using Foundation;
using UIKit;

namespace Frelis.SPO.Tests.PlatformSmoke;

/// <summary>Starts the UIKit application with its scene configuration.</summary>
[Register("SmokeAppDelegate")]
public sealed class SmokeAppDelegate : UIApplicationDelegate
{
    /// <inheritdoc/>
    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions) => true;
}
