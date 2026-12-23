using System.Diagnostics.CodeAnalysis;
using UIKit;

namespace Frelis.SPO.Tests.PlatformSmoke;

internal static class Program
{
    // UIKit instantiates the scene delegate by its registered name in Info.plist. Only its own members are named: keeping all members
    // also keeps those of the base classes, which Native AOT reports as needing dynamic code (IL3050).
    [DynamicDependency("#ctor", typeof(SmokeSceneDelegate))]
    [DynamicDependency(nameof(SmokeSceneDelegate.Window), typeof(SmokeSceneDelegate))]
    [DynamicDependency(nameof(SmokeSceneDelegate.WillConnect), typeof(SmokeSceneDelegate))]
    private static void Main(string[] args) => UIApplication.Main(args, null, typeof(SmokeAppDelegate));
}
