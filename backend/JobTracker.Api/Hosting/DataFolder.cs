namespace JobTracker.Api.Hosting;

/// <summary>
/// For the downloaded program: where your data is kept. It's one folder per user, outside the program's folder, so a
/// new version finds it without copying anything: Documents\JobTracker on Windows, ~/JobTracker on Mac and Linux
/// (on a Mac, Documents would ask for permission). Versions up to 1.6 kept it in a "data" folder next to the
/// program; the first start of a newer version finds the newest such folder nearby and copies it over.
/// The old copy is left as it was.
/// </summary>
public static class DataFolder
{
    public const string FolderName = "JobTracker";
    private static readonly string[] Programs = ["JobTracker.exe", "JobTracker"];

    /// <summary>The folder the data was copied from at this start, if it was.</summary>
    public static string? CopiedFrom { get; private set; }

    /// <summary>Documents\JobTracker on Windows, ~/JobTracker elsewhere.</summary>
    public static string Fixed()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(OperatingSystem.IsWindows() && documents != "" ? documents : home, FolderName);
    }

    /// <summary>The data folder for the downloaded program, with the data from an older copy the first time.</summary>
    public static string Prepare()
    {
        var root = Fixed();
        if (HasData(root)) return root;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var app = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        // Next to this program (unzipped over an old copy), the folders around it, and where zips usually end up.
        List<string> places = [app];
        if (Path.GetDirectoryName(app) is { } parent)
        {
            places.Add(parent);
            if (Path.GetDirectoryName(parent) is { } up) places.Add(up);
        }
        if (OperatingSystem.IsWindows())
            places.AddRange([Path.Combine(home, "Downloads"), Path.Combine(home, "Desktop"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)]);
        if (FindOld(places, depth: 3) is { } old)
        {
            Copy(old, root);
            CopiedFrom = old;
        }
        return root;
    }

    /// <summary>Saved data: anything besides the log files.</summary>
    public static bool HasData(string dir) =>
        Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(e => Path.GetFileName(e) != "logs");

    /// <summary>
    /// The "data" folder of an older copy of the program (a folder with the program and its data), searching each
    /// place a few folders down. With several copies, the one changed most recently.
    /// </summary>
    public static string? FindOld(IEnumerable<string> places, int depth)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        var visited = 0;
        var queue = new Queue<(string Dir, int Depth)>(places.Where(Directory.Exists).Select(p => (Path.GetFullPath(p), 0)));
        while (queue.Count > 0 && visited < 5000) // a full Downloads folder shouldn't slow the start down
        {
            var (dir, level) = queue.Dequeue();
            if (!seen.Add(dir)) continue;
            visited++;
            try
            {
                var data = Path.Combine(dir, "data");
                if (Programs.Any(p => File.Exists(Path.Combine(dir, p))) && HasData(data)) found.Add(data);
                if (level < depth)
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                        if (Path.GetFileName(sub) is not ("data" or "wwwroot" or "node_modules" or ".git") &&
                            !new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint))
                            queue.Enqueue((sub, level + 1));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        }
        return found.OrderByDescending(LastChange).FirstOrDefault();
    }

    private static DateTime LastChange(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();

    /// <summary>
    /// Copies the data, without the log files. jobs.db goes with its jobs.db-wal and jobs.db-shm, so recent changes
    /// come along. A file that's already there is kept (the connector may have started at the same moment).
    /// </summary>
    public static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (relative.Split(Path.DirectorySeparatorChar)[0] == "logs") continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try { File.Copy(file, target, overwrite: false); }
            catch (IOException) when (File.Exists(target)) { }
        }
    }
}
