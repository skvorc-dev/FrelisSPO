using Frelis.SPO.Samples.Platforms;

// Usage: Platforms.Desktop <base address>   (default http://127.0.0.1:5080/spo/)
var address = new Uri(args.Length > 0 ? args[0] : "http://127.0.0.1:5080/spo/");
try
{
    Console.WriteLine(await PlatformRoundTrip.RunAsync(address));
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine("ROUNDTRIP FAILED: " + e.GetType().Name + ": " + e.Message);
    return 1;
}
