namespace Frelis.SPO.Tests.SQLite;

/// <summary>The POSIX locks this process holds on a file, from /proc/locks (Linux only): what a connection holds on its database file while it is open.</summary>
internal static class FileLocks
{
    internal static string Inode(string path)
    {
        using var stat = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("stat", ["-c", "%i", path]) { RedirectStandardOutput = true })!; // Safe: a started process
        var inode = stat.StandardOutput.ReadToEnd().Trim();
        stat.WaitForExit();
        return inode;
    }

    // Lines of /proc/locks: "1: POSIX  ADVISORY  READ <pid> <major>:<minor>:<inode> <start> <end>"; the leading number changes between reads.
    internal static List<string> Held(string inode) =>
        [.. File.ReadAllLines("/proc/locks")
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 8 && parts[1] == "POSIX" && parts[4] == Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && parts[5].EndsWith(":" + inode, StringComparison.Ordinal))
            .Select(parts => string.Join(' ', parts[1..]))
            .Order(StringComparer.Ordinal)];
}
