using System.Diagnostics.CodeAnalysis;
using UIKit;

namespace Frelis.SPO.Tests.PlatformSmoke;

internal static class Program
{
    // UIKit instantiates the scene delegate by its registered name in Info.plist.
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(SmokeSceneDelegate))]
    private static void Main(string[] args) => UIApplication.Main(args, null, typeof(SmokeAppDelegate));
}
