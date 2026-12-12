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
    // /proc/locks lists the locks of the whole machine and the kernel returns it a page per read() call, each call restarting from a position
    // in a list that other processes and threads change meanwhile: a listing can show a lock twice or miss one while any lock anywhere is taken
    // or dropped (found as P1.CI.FLAKE8, under load). The locks of one file do not change here, so read until several snapshots agree.
    internal static List<string> Held(string inode)
    {
        var current = Snapshot(inode);
        for (int agreeing = 1, attempt = 0; agreeing < 3 && attempt < 1000; attempt++)
        {
            var next = Snapshot(inode);
            agreeing = next.SequenceEqual(current) ? agreeing + 1 : 1;
            current = next;
        }

        return current;
    }

    private static List<string> Snapshot(string inode)
    {
        return [.. File.ReadAllText("/proc/locks").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 8 && parts[1] == "POSIX" && parts[4] == Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && parts[5].EndsWith(":" + inode, StringComparison.Ordinal))
            .Select(parts => string.Join(' ', parts[1..]))
            .Order(StringComparer.Ordinal)];
    }
}
