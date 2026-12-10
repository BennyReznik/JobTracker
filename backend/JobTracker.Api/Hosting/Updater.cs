using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace JobTracker.Api.Hosting;

/// <summary>Where new versions go (null: next to this version) and whether the old version is removed after an update.</summary>
public record UpdateSettings(string? Folder = null, bool RemoveOld = true);

/// <summary>How an update is going, for the page. State: idle, downloading, checking, unzipping, starting or failed.</summary>
public record UpdateStatus(string State, int Percent = 0, string? Error = null, string? Folder = null);

/// <summary>What the last update did, for the page's notice: the old folder, and what happened to it (null while it's being removed).</summary>
public record UpdateDone(string From, string? Message);

/// <summary>Why an update stopped, in words for the page.</summary>
public class UpdateException(string message) : Exception(message);

/// <summary>
/// The options an old version passes to the new one it updated to: the old version's folder, its process (the new
/// one waits for it to stop, as both use the same address), and whether to remove the old folder once started.
/// </summary>
public record HandOver(string? UpdatedFrom = null, int? After = null, bool RemoveOld = false)
{
    public const string UpdatedFromOption = "--updated-from", AfterOption = "--after", RemoveOldOption = "--remove-old";

    /// <summary>The hand-over options in args, and the other options.</summary>
    public static (HandOver HandOver, string[] Options) Parse(string[] args)
    {
        var handOver = new HandOver();
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == UpdatedFromOption && i + 1 < args.Length) handOver = handOver with { UpdatedFrom = args[++i] };
            else if (args[i] == AfterOption && i + 1 < args.Length && int.TryParse(args[i + 1], out var pid)) { handOver = handOver with { After = pid }; i++; }
            else if (args[i] == RemoveOldOption) handOver = handOver with { RemoveOld = true };
            else rest.Add(args[i]);
        }
        return (handOver, rest.ToArray());
    }
}

/// <summary>
/// The in-app update of the downloaded program, when you press "Update now":
/// 1. downloads this computer's zip (Windows) or tar.gz (Mac, Linux) from the GitHub release into the folder chosen
///    in Settings (next to this version unless you chose another);
/// 2. checks it against the SHA-256 that GitHub lists for that file, and stops if they differ;
/// 3. unpacks it there as JobTracker-{version}, a new folder, so nothing this version uses is overwritten;
/// 4. starts the new version with the hand-over options, then stops. The new version waits for this one to stop,
///    starts on the same address (the open page reloads into it), and then moves this version's folder to the
///    Recycle Bin (Windows) or the Trash (Mac), or deletes it (Linux), if Settings say so and it is only the program.
/// Your jobs, profile and resume are in the data folder (see DataFolder), which an update never touches. If anything
/// fails before the new version starts, this version keeps running and the page says what went wrong.
/// </summary>
public class Updater(HttpClient http, string dataDirectory, ILogger log, Action stopApp, string[] startOptions)
{
    private const long MaxDownload = 600L << 20; // a release is about 50 MB
    private static readonly StringComparison PathCase = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>This version's folder.</summary>
    public static string AppFolder { get; } = Full(AppContext.BaseDirectory);

    /// <summary>Where new versions go unless you choose another folder: the folder this version's folder is in.</summary>
    public static string DefaultFolder => Path.GetDirectoryName(AppFolder) ?? AppFolder;

    public static string ProgramName => OperatingSystem.IsWindows() ? "JobTracker.exe" : "JobTracker";

    /// <summary>What happens to the old version, for the settings window.</summary>
    public static string RemoveLabel => OperatingSystem.IsWindows() ? "After updating, move the old version to the Recycle Bin"
        : OperatingSystem.IsMacOS() ? "After updating, move the old version to the Trash" : "After updating, delete the old version";

    /// <summary>Set in a new version that an update started: what happened to the old folder.</summary>
    public static UpdateDone? Done { get; set; }

    private readonly Lock _gate = new();
    private UpdateStatus _status = new("idle");

    public UpdateStatus Status { get { lock (_gate) return _status; } }
    private void Set(UpdateStatus s) { lock (_gate) _status = s; }

    private string SettingsFile => Path.Combine(dataDirectory, "update-settings.json");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public UpdateSettings Settings()
    {
        try { return JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(SettingsFile), Json) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>The folder new versions go in: the chosen one if it's still there, otherwise next to this version.</summary>
    public static string FolderFor(UpdateSettings s) =>
        s.Folder is { Length: > 0 } f && Directory.Exists(f) && !IsInside(Full(f), AppFolder) ? Full(f) : DefaultFolder;

    /// <summary>Saves the settings; returns why not if the folder can't be used.</summary>
    public string? Save(UpdateSettings s)
    {
        string? folder = null;
        if (!string.IsNullOrWhiteSpace(s.Folder))
        {
            var f = s.Folder.Trim();
            if (!Path.IsPathFullyQualified(f)) return "Give the full path of a folder.";
            f = Full(f);
            if (!Directory.Exists(f)) return "That folder doesn't exist.";
            if (Same(f, AppFolder) || IsInside(f, AppFolder)) return "That folder is this version's folder, which an update removes. Choose another one.";
            if (!CanWrite(f)) return "Job Tracker can't save files in that folder. Choose another one.";
            if (!Same(f, DefaultFolder)) folder = f; // the default follows the program's folder
        }
        var temp = SettingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new UpdateSettings(folder, s.RemoveOld), Json));
        File.Move(temp, SettingsFile, overwrite: true);
        return null;
    }

    /// <summary>Starts updating to the version in the background; false if an update is already going.</summary>
    public bool Start(NewVersion version)
    {
        lock (_gate)
        {
            if (_status.State is not ("idle" or "failed")) return false;
            _status = new("downloading");
        }
        _ = Task.Run(() => InstallAsync(version));
        return true;
    }

    private async Task InstallAsync(NewVersion v)
    {
        var settings = Settings();
        var folder = FolderFor(settings);
        var download = Path.Combine(folder, $"JobTracker-{v.Version}{ArchiveExtension(v.Download)}.download");
        try
        {
            if (v.Download is null || v.Sha256 is null) throw new UpdateException("This release can't be installed from Job Tracker. Download it yourself.");
            log.LogInformation("Updating to {Version} in {Folder}", v.Version, folder);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
            await DownloadAsync(http, v.Download, download, p => Set(new("downloading", p, Folder: folder)), timeout.Token);
            Set(new("checking", 100, Folder: folder));
            if (!HashMatches(download, v.Sha256))
                throw new UpdateException("The download doesn't match the release's SHA-256, so it wasn't used. Try again later, or download it yourself.");
            Set(new("unzipping", 100, Folder: folder));
            var app = Unpack(download, ArchiveExtension(v.Download), folder, v.Version);
            TryDelete(download);
            Set(new("starting", 100, Folder: app));
            log.LogInformation("Starting version {Version} from {Folder}; this version stops", v.Version, app);
            var timer = Stopwatch.StartNew();
            StartNew(app, AppFolder, settings.RemoveOld, startOptions);
            // A new program's first start can wait for the antivirus to scan it, on Windows up to half a minute.
            log.LogInformation("Version {Version} started after {Seconds} s", v.Version, timer.Elapsed.TotalSeconds.ToString("0.0"));
            await Task.Delay(1500); // so the page sees "starting" before this version stops
            stopApp();
        }
        catch (Exception e)
        {
            TryDelete(download);
            var message = e switch
            {
                UpdateException => e.Message,
                UnauthorizedAccessException => $"Job Tracker can't save files in {folder}. Choose another folder in Settings.",
                HttpRequestException or TaskCanceledException => $"The download failed ({e.Message}). Check your internet connection and try again.",
                _ => $"The update failed: {e.Message}",
            };
            log.LogWarning(e, "Update to {Version} failed: {Message}", v.Version, message);
            Set(new("failed", 0, message, folder));
        }
    }

    /// <summary>".zip" or ".tar.gz", from the download's name.</summary>
    public static string ArchiveExtension(string? url) => url?.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) == true ? ".tar.gz" : ".zip";

    /// <summary>Downloads url into file, saying the percentage done as it goes.</summary>
    public static async Task DownloadAsync(HttpClient http, string url, string file, Action<int> progress, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"JobTracker/{AppInfo.Version}");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        if (total > MaxDownload) throw new UpdateException("The download is much larger than a release, so it was stopped.");
        await using var from = await response.Content.ReadAsStreamAsync(token);
        await using var to = File.Create(file);
        var buffer = new byte[1 << 16];
        long done = 0;
        int read, last = -1;
        while ((read = await from.ReadAsync(buffer, token)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, read), token);
            done += read;
            if (done > MaxDownload) throw new UpdateException("The download is much larger than a release, so it was stopped.");
            var percent = total > 0 ? (int)(done * 100 / total.Value) : 0;
            if (percent != last) progress(last = percent);
        }
    }

    public static bool HashMatches(string file, string sha256)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream)) == sha256.ToLowerInvariant();
    }

    /// <summary>
    /// Unpacks a release (a .zip or .tar.gz with one JobTracker-{platform} folder) into folder/JobTracker-{version},
    /// or "… (2)" if that's taken, and returns that folder. It unpacks beside it first, so a half-unpacked copy is never left.
    /// </summary>
    public static string Unpack(string archive, string extension, string folder, string version)
    {
        var staging = Path.Combine(folder, $".JobTracker-{version}-unpacking");
        TryDeleteFolder(staging);
        try
        {
            if (extension == ".tar.gz") ExtractTarGz(archive, staging);
            else ZipFile.ExtractToDirectory(archive, staging); // refuses entries that would land outside staging
            var inner = Directory.Exists(staging)
                ? Directory.GetDirectories(staging).FirstOrDefault(d => File.Exists(Path.Combine(d, ProgramName)))
                : null;
            if (inner is null) throw new UpdateException("The download doesn't contain the program. Download it yourself.");
            var target = Unique(Path.Combine(folder, $"JobTracker-{version}"));
            Directory.Move(inner, target);
            if (!OperatingSystem.IsWindows())
            {
                var program = Path.Combine(target, ProgramName);
                File.SetUnixFileMode(program, File.GetUnixFileMode(program) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            }
            return target;
        }
        finally { TryDeleteFolder(staging); }
    }

    /// <summary>
    /// Unpacks a .tar.gz: folders and plain files only (no links), never outside the folder, and without the "._"
    /// files a Mac may add. Files keep their permissions, so the program can still run.
    /// </summary>
    private static void ExtractTarGz(string archive, string to)
    {
        var root = Full(to);
        Directory.CreateDirectory(root);
        using var file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry() is { } entry)
        {
            var name = entry.Name.Replace('\\', '/').TrimStart('/');
            if (name.Split('/').Any(part => part.StartsWith("._"))) continue;
            var path = Full(Path.Combine(root, name));
            if (!IsInside(path, root)) throw new UpdateException("The download has files outside its folder, so it wasn't used.");
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(path);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    entry.ExtractToFile(path, overwrite: false);
                    break;
                // Links and other kinds aren't part of a release.
            }
        }
    }

    /// <summary>Starts the version in app, telling it which folder and process it replaces.</summary>
    public static void StartNew(string app, string oldFolder, bool removeOld, string[] options)
    {
        string[] handOver = [.. options, HandOver.UpdatedFromOption, oldFolder, HandOver.AfterOption, Environment.ProcessId.ToString(),
            .. removeOld ? [HandOver.RemoveOldOption] : Array.Empty<string>()];
        var program = Path.Combine(app, ProgramName);
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows()) start = new(program);
        else
        {
            // On a Mac the program usually runs in a Terminal window, which ends this version's process group when it
            // closes; nohup in the background lets the new version outlive it. Its log file still records everything.
            start = new("/bin/sh");
            foreach (var a in new[] { "-c", "nohup \"$0\" \"$@\" >/dev/null 2>&1 &", program }) start.ArgumentList.Add(a);
        }
        foreach (var a in handOver) start.ArgumentList.Add(a);
        start.UseShellExecute = false;
        start.WorkingDirectory = app; // not the old folder, which couldn't be removed while it's a working directory on Windows
        using var process = Process.Start(start) ?? throw new UpdateException("The new version didn't start.");
    }

    /// <summary>Waits for a process to end, up to max.</summary>
    public static void WaitForExit(int pid, TimeSpan max)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.WaitForExit(max);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // already gone
    }

    /// <summary>
    /// Removes the old version's folder after an update, if it's only the program (see CanRemove). Returns what happened,
    /// in words for the page. Windows (or an antivirus checking it) may hold the old program file for a while after it
    /// stopped: it waits for the file to be free, up to wait, so the folder is never left half removed.
    /// </summary>
    public static string RemoveOld(string old, string replacement, string dataDirectory, TimeSpan? wait = null)
    {
        if (CanRemove(old, replacement, dataDirectory) is { } reason) return $"The old version in {old} was left where it is: {reason}. You can delete it yourself.";
        var until = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(30));
        while (InUse(Path.Combine(old, ProgramName)))
        {
            if (DateTime.UtcNow >= until) return $"The old version in {old} is still in use, so it was left where it is. You can delete it yourself.";
            Thread.Sleep(1000);
        }
        for (var attempt = 1; ; attempt++)
        {
            try { return $"The old version in {old} {Remove(old)}."; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5) { Thread.Sleep(1000); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"The old version in {old} couldn't be removed ({e.Message}). You can delete it yourself."; }
        }
    }

    /// <summary>Whether another program (or Windows) still has the file open.</summary>
    public static bool InUse(string file)
    {
        try
        {
            using var _ = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    // Files that a folder of the program can have besides the new version's own: .NET files of older versions, and
    // the files Windows and macOS leave in folders you open.
    private static readonly string[] AppExtensions = [".dll", ".so", ".dylib", ".pdb", ".json", ".exe"];
    private static readonly string[] SystemFiles = [".DS_Store", "Thumbs.db", "desktop.ini"];

    /// <summary>
    /// Why the old folder must stay, or null if it's only a copy of the program: its program and wwwroot are there, and
    /// nothing else that the new version doesn't have, such as your own files or the data of versions up to 1.6 (kept
    /// in a "data" folder next to the program). Never a folder such as Downloads or Documents, the data folder, or a
    /// folder that holds the new version.
    /// </summary>
    public static string? CanRemove(string old, string replacement, string dataDirectory)
    {
        old = Full(old);
        replacement = Full(replacement);
        var data = Full(dataDirectory);
        if (!Directory.Exists(old)) return "it isn't there anymore";
        if (Same(old, replacement) || IsInside(replacement, old) || IsInside(old, replacement)) return "the new version is in the same folder";
        if (Same(old, data) || IsInside(data, old)) return "your data is saved in it";
        if (IsSpecial(old)) return "it isn't the program's own folder";
        if (!File.Exists(Path.Combine(old, ProgramName)) || !Directory.Exists(Path.Combine(old, "wwwroot")))
            return "it doesn't look like a copy of Job Tracker";
        if (DataFolder.HasData(Path.Combine(old, "data"))) return "it has saved data in it";
        var folders = Directory.GetDirectories(replacement).Select(Path.GetFileName).Append("data").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = Directory.GetFiles(replacement).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var other = Directory.GetDirectories(old).Select(Path.GetFileName).FirstOrDefault(d => !folders.Contains(d))
            ?? Directory.GetFiles(old).Select(Path.GetFileName).FirstOrDefault(f => !files.Contains(f) && !SystemFiles.Contains(f, StringComparer.OrdinalIgnoreCase)
                && !AppExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        return other is null ? null : $"it has {other} in it, which isn't part of Job Tracker";
    }

    // Home, Desktop, Documents, Downloads, the system's folders, a drive, and any folder that holds one of them.
    private static bool IsSpecial(string dir)
    {
        if (Same(dir, Path.GetPathRoot(dir) ?? "")) return true;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var special = new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(Environment.GetFolderPath).Append(home == "" ? "" : Path.Combine(home, "Downloads")).Where(p => p != "").Select(Full);
        return special.Any(s => Same(dir, s) || IsInside(s, dir));
    }

    /// <summary>Moves the folder to the Recycle Bin or the Trash where it can, otherwise deletes it; says which.</summary>
    private static string Remove(string dir)
    {
        if (OperatingSystem.IsWindows() && RecycleBin.Send(dir)) return "was moved to the Recycle Bin";
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                Directory.Move(dir, Unique(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash", Path.GetFileName(dir))));
                return "was moved to the Trash";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // another disk, or no access: delete it
        }
        Directory.Delete(dir, recursive: true);
        return "was deleted";
    }

    public static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static bool Same(string a, string b) => string.Equals(Full(a), Full(b), PathCase);
    private static bool IsInside(string path, string folder) => Full(path).StartsWith(Full(folder) + Path.DirectorySeparatorChar, PathCase);

    private static string Unique(string path)
    {
        var candidate = path;
        for (var n = 2; Directory.Exists(candidate) || File.Exists(candidate); n++) candidate = $"{path} ({n})";
        return candidate;
    }

    private static bool CanWrite(string folder)
    {
        var probe = Path.Combine(folder, $".JobTracker-{Guid.NewGuid():N}.tmp");
        try { File.WriteAllText(probe, ""); File.Delete(probe); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Windows' Recycle Bin, through the shell, with no questions or progress windows.</summary>
    private static class RecycleBin
    {
        public static bool Send(string dir)
        {
            var op = new ShFileOp
            {
                Func = 3, // delete
                From = dir + '\0', // a list ending in two nulls; marshalling adds the second
                Flags = 0x0040 | 0x0010 | 0x0400 | 0x0004, // allow undo (Recycle Bin), no confirmation, no error windows, silent
            };
            return SHFileOperationW(ref op) == 0 && !op.Aborted && !Directory.Exists(dir);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShFileOp
        {
            public IntPtr Window;
            public uint Func;
            public string From;
            public string? To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
            public IntPtr NameMappings;
            public string? ProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperationW(ref ShFileOp op);
    }
}
