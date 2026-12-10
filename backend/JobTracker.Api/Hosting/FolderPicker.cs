using System.Diagnostics;
using System.Runtime.InteropServices;

namespace JobTracker.Api.Hosting;

/// <summary>
/// The system's own "choose a folder" window, for the settings window: a web page can't give the app a folder's path.
/// Windows: the Explorer folder dialog, in front of the browser. Mac: Finder's (osascript). Linux: zenity or kdialog
/// if one is installed; otherwise the page has only the text field.
/// </summary>
public static class FolderPicker
{
    static readonly SemaphoreSlim one = new(1, 1);

    public static bool Available => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || LinuxTool() is not null;

    /// <summary>The chosen folder, or null if the window was closed without choosing.</summary>
    public static async Task<string?> PickAsync(string start, string title)
    {
        if (!await one.WaitAsync(0)) return null; // one window at a time
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string? picked = null;
                Exception? failed = null;
                var thread = new Thread(() => { try { picked = Windows.Pick(start, title); } catch (Exception e) { failed = e; } });
                thread.SetApartmentState(ApartmentState.STA); // the shell's dialogs need it
                thread.Start();
                await Task.Run(thread.Join);
                return failed is null ? picked : throw failed;
            }
            if (OperatingSystem.IsMacOS())
                return await RunAsync("osascript", ["-e", "on run argv", "-e",
                    "POSIX path of (choose folder with prompt (item 1 of argv) default location (POSIX file (item 2 of argv)))", "-e", "end run", title, start]);
            return LinuxTool() switch
            {
                "zenity" => await RunAsync("zenity", ["--file-selection", "--directory", $"--title={title}", $"--filename={start}/"]),
                "kdialog" => await RunAsync("kdialog", ["--getexistingdirectory", start, "--title", title]),
                _ => null
            };
        }
        finally { one.Release(); }
    }

    static string? LinuxTool() => !OperatingSystem.IsLinux() ? null
        : new[] { "zenity", "kdialog" }.FirstOrDefault(t => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => d != "" && File.Exists(Path.Combine(d, t))));

    // The tool prints the chosen folder; it ends with an error code when you cancel.
    static async Task<string?> RunAsync(string tool, string[] args)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var path = (await output).Trim();
        return process.ExitCode == 0 && path != "" ? Updater.Full(path) : null;
    }

    static class Windows
    {
        const uint PickFolders = 0x20, FileSystemOnly = 0x40, FilePath = 0x80058000;
        const int Cancelled = unchecked((int)0x800704C7);

        public static string? Pick(string start, string title)
        {
            var dialog = (IFileOpenDialog)new FileOpenDialog();
            try
            {
                dialog.GetOptions(out var options);
                dialog.SetOptions(options | PickFolders | FileSystemOnly);
                dialog.SetTitle(title);
                if (Directory.Exists(start))
                {
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(start, IntPtr.Zero, ref iid, out var folder) == 0) dialog.SetFolder(folder);
                }
                // Owned by the window in front (the browser, where you just clicked), so it opens on top of it.
                var result = dialog.Show(GetForegroundWindow());
                if (result == Cancelled) return null;
                Marshal.ThrowExceptionForHR(result);
                dialog.GetResult(out var item);
                item.GetDisplayName(FilePath, out var path);
                return path;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        // IFileOpenDialog's methods up to GetResult, in the order of its vtable (IModalWindow, then IFileDialog).
        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItem item);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
    }
}
