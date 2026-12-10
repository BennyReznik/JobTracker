using System.Runtime.InteropServices;

namespace JobTracker.Api.Hosting;

/// <summary>
/// The downloaded Windows program is built without a console window (OutputType WinExe in JobTracker.Api.csproj),
/// so double-clicking it opens only the browser. Started from a terminal, it writes to that terminal instead.
/// Options that keep it running with no page to close (--OpenBrowser=false, --StopWhenClosed=false) get a window of their own,
/// since closing it is then the way to stop the app. On macOS and Linux nothing changes.
/// </summary>
public static class DesktopWindow
{
    /// <summary>Whether messages written to the console can be seen (a window or the terminal it was started from).</summary>
    public static bool Visible { get; private set; } = true;

    // A window opened for this program alone, which closes when it ends: wait before closing it on an error.
    static bool ownWindow;

    /// <summary>Call first, before anything writes to the console.</summary>
    public static void Init(bool keepWindow)
    {
        if (!OperatingSystem.IsWindows() || HasConsole()) return; // macOS, Linux, or a console build (dotnet run)
        if (AttachConsole(AttachParentProcess)) { Visible = true; return; } // started from a terminal
        ownWindow = Visible = keepWindow && AllocConsole();
    }

    /// <summary>Shows a message that needs reading: in the window or terminal, or in a message box if there's neither.</summary>
    public static void Tell(string message)
    {
        if (OperatingSystem.IsWindows() && !Visible)
        {
            MessageBoxW(IntPtr.Zero, message.Trim(), "Job Tracker", MessageBoxIconInformation);
            return;
        }
        Console.Error.WriteLine();
        Console.Error.WriteLine(message);
        if (!ownWindow) return;
        Console.Error.WriteLine("Press Enter to close this window.");
        try { Console.ReadLine(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
    }

    static bool HasConsole() => GetConsoleWindow() != IntPtr.Zero;

    const int AttachParentProcess = -1;
    const uint MessageBoxIconInformation = 0x40;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
